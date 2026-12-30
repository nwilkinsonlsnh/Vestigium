using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

namespace Vestigium.Helpers.Network.Elevated.Tests;

internal static class TestRepoPaths
{
    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Vestigium.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing Vestigium.slnx.");
    }

    public static string GetHostDllPath()
    {
        // ProjectReference copies Vestigium.Helpers.Network.Elevated.Host.dll into our test output directory.
        var path = Path.Combine(AppContext.BaseDirectory, "Vestigium.Helpers.Network.Elevated.Host.dll");
        if (!File.Exists(path))
            throw new FileNotFoundException("Host assembly not found in test output directory.", path);
        return path;
    }
}

/// <summary>
/// Launches the real Vestigium.Helpers.Network.Elevated.Host process as the current user (no UAC/sudo prompt)
/// so end-to-end IPC, handshake, cancellation, idle timeout, and one-command lifetime run on all 3 OSes in CI.
/// </summary>
internal sealed class SameUserHostLauncher : IElevationLauncher
{
    private readonly bool _setcap;

    public SameUserHostLauncher(bool setcap = false) => _setcap = setcap;

    public int LaunchCount { get; private set; }
    public Process? LastProcess { get; private set; }

    public async Task<ElevationLaunchOutcome> LaunchAsync(ElevationLaunchContext context, CancellationToken cancellationToken)
    {
        LaunchCount++;
        var hostDll = TestRepoPaths.GetHostDllPath();
        var idleSeconds = Math.Max(1, (int)Math.Ceiling(context.IdleTimeout.TotalSeconds));

        if (OperatingSystem.IsWindows())
            return await LaunchWindowsSameUserAsync(hostDll, context, idleSeconds, cancellationToken).ConfigureAwait(false);

        return await LaunchUnixSameUserAsync(hostDll, context, idleSeconds, cancellationToken).ConfigureAwait(false);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task<ElevationLaunchOutcome> LaunchWindowsSameUserAsync(
        string hostDll,
        ElevationLaunchContext context,
        int idleSeconds,
        CancellationToken cancellationToken)
    {
        var pipeName = WindowsPipeChannel.GeneratePipeName();
        var userSid = WindowsIdentity.GetCurrent().User!.Value;

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(hostDll);
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add("--client-pid");
        psi.ArgumentList.Add(context.ClientPid.ToString());
        psi.ArgumentList.Add("--user-sid");
        psi.ArgumentList.Add(userSid);
        psi.ArgumentList.Add("--token");
        psi.ArgumentList.Add(context.Token);
        psi.ArgumentList.Add("--idle-seconds");
        psi.ArgumentList.Add(idleSeconds.ToString());
        if (_setcap)
            psi.ArgumentList.Add("--setcap");

        var proc = Process.Start(psi)!;
        LastProcess = proc;

        var channel = await WindowsPipeChannel.ConnectClientAsync(
            pipeName,
            expectedServerPid: proc.Id,
            timeout: TimeSpan.FromSeconds(15),
            cancellationToken).ConfigureAwait(false);

        return new ElevationLaunchOutcome(
            ElevationStartResult.Started(),
            Channel: channel,
            HelperPid: proc.Id,
            WaitForExitAsync: async wait =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(wait);
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch { }
            },
            Kill: () =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });
    }

    private async Task<ElevationLaunchOutcome> LaunchUnixSameUserAsync(
        string hostDll,
        ElevationLaunchContext context,
        int idleSeconds,
        CancellationToken cancellationToken)
    {
        var listener = UnixSocketListener.Create();
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(hostDll);
        psi.ArgumentList.Add("--socket");
        psi.ArgumentList.Add(listener.SocketPath);
        psi.ArgumentList.Add("--client-pid");
        psi.ArgumentList.Add(context.ClientPid.ToString());
        psi.ArgumentList.Add("--token");
        psi.ArgumentList.Add(context.Token);
        psi.ArgumentList.Add("--idle-seconds");
        psi.ArgumentList.Add(idleSeconds.ToString());
        if (_setcap)
            psi.ArgumentList.Add("--setcap");

        var proc = Process.Start(psi)!;
        LastProcess = proc;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        var channel = await listener.AcceptHelperAsync(
            expectRoot: false,
            expectedHelperPid: proc.Id,
            allowedSameUserUid: PeerCheck.GetCurrentEffectiveUid(),
            timeoutCts.Token).ConfigureAwait(false);

        return new ElevationLaunchOutcome(
            ElevationStartResult.Started(),
            Channel: channel,
            HelperPid: proc.Id,
            WaitForExitAsync: async wait =>
            {
                try
                {
                    using var cts = new CancellationTokenSource(wait);
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch { }
            },
            Kill: () =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });
    }
}

internal sealed class DecliningLauncher : IElevationLauncher
{
    public int LaunchCount { get; private set; }

    public Task<ElevationLaunchOutcome> LaunchAsync(ElevationLaunchContext context, CancellationToken cancellationToken)
    {
        LaunchCount++;
        return Task.FromResult(new ElevationLaunchOutcome(ElevationStartResult.Declined("User declined prompt.")));
    }
}

internal sealed class InMemoryChannelPair : IAsyncDisposable
{
    public IElevationChannel Client { get; }
    public IElevationChannel Server { get; }

    private readonly PipeStreamPair _pair;

    public InMemoryChannelPair()
    {
        _pair = new PipeStreamPair();
        Client = new StreamElevationChannel(_pair.ClientStream);
        Server = new StreamElevationChannel(_pair.ServerStream);
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync().ConfigureAwait(false);
        await Server.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class PipeStreamPair
    {
        private readonly System.IO.Pipelines.Pipe _c2s = new();
        private readonly System.IO.Pipelines.Pipe _s2c = new();

        public Stream ClientStream { get; }
        public Stream ServerStream { get; }

        public PipeStreamPair()
        {
            ClientStream = new DuplexPipeStream(_s2c.Reader.AsStream(), _c2s.Writer.AsStream());
            ServerStream = new DuplexPipeStream(_c2s.Reader.AsStream(), _s2c.Writer.AsStream());
        }
    }

    private sealed class DuplexPipeStream(Stream readStream, Stream writeStream) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => writeStream.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => writeStream.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => readStream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => readStream.ReadAsync(buffer, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => writeStream.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => writeStream.WriteAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { writeStream.Dispose(); } catch { }
                try { readStream.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
