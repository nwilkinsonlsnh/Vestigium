using System.Net.Sockets;
using System.Security.Cryptography;

namespace Vestigium.Helpers.Network.Elevated;

internal sealed class UnixSocketListener : IAsyncDisposable
{
    private readonly Socket _listener;
    private int _disposed;

    public string DirectoryPath { get; }
    public string SocketPath { get; }

    private UnixSocketListener(Socket listener, string directoryPath, string socketPath)
    {
        _listener = listener;
        DirectoryPath = directoryPath;
        SocketPath = socketPath;
    }

    public static UnixSocketListener Create(string? baseDirectoryOverride = null)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("UnixSocketListener is for Linux and macOS.");

        var root = ResolveSocketBaseDirectory(baseDirectoryOverride);
        var folderName = $"velev-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()}";
        var dirPath = Path.Combine(root, folderName);
        var sockPath = Path.Combine(dirPath, "h.sock");

        // Ensure Unix sun_path limit (< 100 bytes) is respected, especially on macOS.
        if (sockPath.Length >= 96 && baseDirectoryOverride is null)
        {
            dirPath = Path.Combine("/tmp", folderName);
            sockPath = Path.Combine(dirPath, "h.sock");
        }

        Directory.CreateDirectory(dirPath);
        File.SetUnixFileMode(dirPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(sockPath));
            File.SetUnixFileMode(sockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(1);
            return new UnixSocketListener(listener, dirPath, sockPath);
        }
        catch
        {
            listener.Dispose();
            CleanupDirectory(dirPath);
            throw;
        }
    }

    public async Task<IElevationChannel> AcceptHelperAsync(
        bool expectRoot,
        int? expectedHelperPid,
        uint? allowedSameUserUid,
        CancellationToken cancellationToken)
    {
        var accepted = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!PeerCheck.TryGetUnixPeerCredentials(accepted, out var peer) ||
                !PeerCheck.IsClientPeerAccepted(peer, expectRoot, expectedHelperPid, allowedSameUserUid))
            {
                accepted.Dispose();
                throw new UnauthorizedAccessException($"Refused Unix socket helper connection from PID {peer.Pid}, UID {peer.Uid}.");
            }

            var stream = new NetworkStream(accepted, ownsSocket: true);
            return new StreamElevationChannel(stream, onDispose: () =>
            {
                try { _listener.Dispose(); } catch { }
                CleanupDirectory(DirectoryPath);
            });
        }
        catch
        {
            accepted.Dispose();
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        try { _listener.Dispose(); } catch { }
        CleanupDirectory(DirectoryPath);
        return ValueTask.CompletedTask;
    }

    private static string ResolveSocketBaseDirectory(string? baseDirectoryOverride)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectoryOverride))
            return baseDirectoryOverride;

        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdg) && Directory.Exists(xdg))
            return xdg;

        return Path.GetTempPath();
    }

    internal static void CleanupDirectory(string dirPath)
    {
        try
        {
            if (Directory.Exists(dirPath))
                Directory.Delete(dirPath, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}

internal static class UnixSocketChannel
{
    public static async Task<IElevationChannel> ConnectToClientAsync(
        string socketPath,
        int expectedClientPid,
        uint expectedClientUid,
        CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("UnixSocketChannel is for Linux and macOS.");

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);

            if (!PeerCheck.TryGetUnixPeerCredentials(socket, out var peer) ||
                !PeerCheck.IsHelperPeerAccepted(peer, expectedClientPid, expectedClientUid))
            {
                socket.Dispose();
                throw new UnauthorizedAccessException($"Refused Unix socket client PID {peer.Pid}, UID {peer.Uid} (expected PID {expectedClientPid}, UID {expectedClientUid}).");
            }

            var stream = new NetworkStream(socket, ownsSocket: true);
            return new StreamElevationChannel(stream);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
