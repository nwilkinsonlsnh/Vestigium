using System.Diagnostics;

namespace Vestigium.Helpers.Network.Elevated;

internal sealed class UnixLauncher : IElevationLauncher
{
    public const string SudoPath = "/usr/bin/sudo";
    public const string PkexecPath = "/usr/bin/pkexec";

    public static ProcessStartInfo BuildStartInfo(
        ElevationMethod method,
        string helperPath,
        string socketPath,
        int clientPid,
        string token,
        int idleSeconds,
        bool isMacOs,
        string? dotnetHostPath = null)
    {
        var effectiveMethod = method == ElevationMethod.Auto ? ElevationMethod.Sudo : method;
        if (isMacOs && effectiveMethod != ElevationMethod.Sudo)
            effectiveMethod = ElevationMethod.Sudo;

        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = false
        };

        var useDotnetHost = !string.IsNullOrWhiteSpace(dotnetHostPath) && File.Exists($"{helperPath}.dll");

        switch (effectiveMethod)
        {
            case ElevationMethod.Sudo:
                psi.FileName = SudoPath;
                psi.ArgumentList.Add("--");
                if (useDotnetHost)
                {
                    psi.ArgumentList.Add(dotnetHostPath!);
                    psi.ArgumentList.Add($"{helperPath}.dll");
                }
                else
                {
                    psi.ArgumentList.Add(helperPath);
                }
                break;

            case ElevationMethod.Pkexec:
                psi.FileName = PkexecPath;
                if (useDotnetHost)
                {
                    psi.ArgumentList.Add(dotnetHostPath!);
                    psi.ArgumentList.Add($"{helperPath}.dll");
                }
                else
                {
                    psi.ArgumentList.Add(helperPath);
                }
                break;

            case ElevationMethod.Setcap:
                psi.FileName = helperPath;
                break;

            default:
                throw new NotSupportedException($"Unsupported Unix elevation method: {effectiveMethod}.");
        }

        psi.ArgumentList.Add("--socket");
        psi.ArgumentList.Add(socketPath);
        psi.ArgumentList.Add("--client-pid");
        psi.ArgumentList.Add(clientPid.ToString());
        psi.ArgumentList.Add("--token");
        psi.ArgumentList.Add(token);
        psi.ArgumentList.Add("--idle-seconds");
        psi.ArgumentList.Add(idleSeconds.ToString());
        if (effectiveMethod == ElevationMethod.Setcap)
            psi.ArgumentList.Add("--setcap");

        return psi;
    }

    internal static string? ResolveFallbackDotnetHost()
    {
        // If .NET is installed in a standard system location, the native apphost finds it even under sudo env_reset.
        if (File.Exists("/usr/share/dotnet/dotnet") ||
            File.Exists("/usr/local/share/dotnet/dotnet") ||
            File.Exists("/etc/dotnet/install_location"))
        {
            return null;
        }

        // Fallback for user-local installs (e.g. ~/.dotnet) where sudo strips DOTNET_ROOT.
        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot))
        {
            var candidate = Path.Combine(dotnetRoot, "dotnet");
            if (File.Exists(candidate))
                return candidate;
        }

        // Infer from the running runtime assembly location: <root>/shared/Microsoft.NETCore.App/<ver>/System.Private.CoreLib.dll
        var coreLib = typeof(object).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(coreLib))
        {
            var dir = Directory.GetParent(coreLib)?.Parent?.Parent?.Parent;
            if (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "dotnet");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    public async Task<ElevationLaunchOutcome> LaunchAsync(ElevationLaunchContext context, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
            return new ElevationLaunchOutcome(ElevationStartResult.NotAvailable("Unix launcher is only available on Linux and macOS."));

        var effectiveMethod = context.IsSetcap
            ? ElevationMethod.Setcap
            : context.Method == ElevationMethod.Auto
                ? ElevationMethod.Sudo
                : context.Method;

        if (OperatingSystem.IsMacOS() && effectiveMethod != ElevationMethod.Sudo)
            effectiveMethod = ElevationMethod.Sudo;

        if (effectiveMethod == ElevationMethod.Sudo && !File.Exists(SudoPath))
            return new ElevationLaunchOutcome(ElevationStartResult.NotAvailable($"{SudoPath} is not installed."));
        if (effectiveMethod == ElevationMethod.Pkexec && !File.Exists(PkexecPath))
            return new ElevationLaunchOutcome(ElevationStartResult.NotAvailable($"{PkexecPath} is not installed."));

        var listener = UnixSocketListener.Create();
        Process? proc = null;

        try
        {
            var idleSeconds = Math.Max(1, (int)Math.Ceiling(context.IdleTimeout.TotalSeconds));
            var fallbackDotnet = effectiveMethod is ElevationMethod.Sudo or ElevationMethod.Pkexec
                ? ResolveFallbackDotnetHost()
                : null;
            var psi = BuildStartInfo(
                effectiveMethod,
                context.HelperPath,
                listener.SocketPath,
                context.ClientPid,
                context.Token,
                idleSeconds,
                OperatingSystem.IsMacOS(),
                fallbackDotnet);

            proc = Process.Start(psi);
            if (proc is null)
            {
                await listener.DisposeAsync().ConfigureAwait(false);
                return new ElevationLaunchOutcome(ElevationStartResult.Failed("Elevated helper process did not start."));
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(context.StartTimeout);

            var expectRoot = effectiveMethod is ElevationMethod.Sudo or ElevationMethod.Pkexec;
            var expectedPid = effectiveMethod == ElevationMethod.Setcap ? proc.Id : (int?)null;
            var allowedSameUserUid = effectiveMethod == ElevationMethod.Setcap ? PeerCheck.GetCurrentEffectiveUid() : (uint?)null;

            var acceptTask = listener.AcceptHelperAsync(expectRoot, expectedPid, allowedSameUserUid, timeoutCts.Token);
            var exitTask = proc.WaitForExitAsync(timeoutCts.Token);

            var completed = await Task.WhenAny(acceptTask, exitTask).ConfigureAwait(false);
            if (completed == exitTask)
            {
                timeoutCts.Cancel();
                var exitCode = proc.ExitCode;
                proc.Dispose();
                await listener.DisposeAsync().ConfigureAwait(false);

                // pkexec returns 126 when dismissed, 127 when not authorized; sudo returns 1 on auth cancel/failure.
                if (exitCode is 1 or 126 or 127)
                    return new ElevationLaunchOutcome(ElevationStartResult.Declined($"Elevation prompt was declined or failed authentication (exit code {exitCode})."));

                return new ElevationLaunchOutcome(ElevationStartResult.Failed($"Elevated helper exited before connecting (exit code {exitCode})."));
            }

            var channel = await acceptTask.ConfigureAwait(false);
            var startedProc = proc;
            return new ElevationLaunchOutcome(
                ElevationStartResult.Started(),
                Channel: channel,
                HelperPid: startedProc.Id,
                WaitForExitAsync: async wait =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(wait);
                        await startedProc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch { }
                    finally { startedProc.Dispose(); }
                },
                Kill: () =>
                {
                    try { if (!startedProc.HasExited) startedProc.Kill(entireProcessTree: true); } catch { }
                    try { startedProc.Dispose(); } catch { }
                });
        }
        catch (OperationCanceledException)
        {
            if (proc is not null)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                proc.Dispose();
            }
            await listener.DisposeAsync().ConfigureAwait(false);
            return new ElevationLaunchOutcome(ElevationStartResult.Failed("Timed out waiting for elevated helper to connect."));
        }
        catch (Exception ex)
        {
            if (proc is not null)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                proc.Dispose();
            }
            await listener.DisposeAsync().ConfigureAwait(false);
            return new ElevationLaunchOutcome(ElevationStartResult.Failed($"Failed to start elevated helper: {ex.Message}"));
        }
    }
}
