using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Vestigium.Helpers.Network.Elevated;

internal sealed class WindowsLauncher : IElevationLauncher
{
    private const int ErrorCancelled = 1223;

    [SupportedOSPlatform("windows")]
    public static ProcessStartInfo BuildStartInfo(
        string helperPath,
        string pipeName,
        int clientPid,
        string userSid,
        string token,
        int idleSeconds)
    {
        var args = $"--pipe \"{pipeName}\" --client-pid {clientPid} --user-sid \"{userSid}\" --token \"{token}\" --idle-seconds {idleSeconds}";
        return new ProcessStartInfo
        {
            FileName = helperPath,
            Arguments = args,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
    }

    public async Task<ElevationLaunchOutcome> LaunchAsync(ElevationLaunchContext context, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return new ElevationLaunchOutcome(ElevationStartResult.NotAvailable("Windows UAC launcher is only available on Windows."));

        return await LaunchWindowsAsync(context, cancellationToken).ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<ElevationLaunchOutcome> LaunchWindowsAsync(ElevationLaunchContext context, CancellationToken cancellationToken)
    {
        var userSid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrWhiteSpace(userSid))
            return new ElevationLaunchOutcome(ElevationStartResult.Failed("Could not determine the current Windows user SID."));

        var pipeName = WindowsPipeChannel.GeneratePipeName();
        var idleSeconds = Math.Max(1, (int)Math.Ceiling(context.IdleTimeout.TotalSeconds));
        var psi = BuildStartInfo(context.HelperPath, pipeName, context.ClientPid, userSid, context.Token, idleSeconds);

        Process? proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new ElevationLaunchOutcome(ElevationStartResult.Declined("User declined the UAC elevation prompt."));
        }
        catch (Exception ex)
        {
            return new ElevationLaunchOutcome(ElevationStartResult.Failed($"Failed to start elevated helper: {ex.Message}"));
        }

        if (proc is null)
            return new ElevationLaunchOutcome(ElevationStartResult.Failed("Elevated helper process did not start."));

        try
        {
            var helperPid = proc.Id;
            var channel = await WindowsPipeChannel.ConnectClientAsync(
                pipeName,
                expectedServerPid: helperPid,
                timeout: context.StartTimeout,
                cancellationToken).ConfigureAwait(false);

            return new ElevationLaunchOutcome(
                ElevationStartResult.Started(),
                Channel: channel,
                HelperPid: helperPid,
                WaitForExitAsync: async wait =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(wait);
                        await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch { }
                    finally { proc.Dispose(); }
                },
                Kill: () =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    try { proc.Dispose(); } catch { }
                });
        }
        catch (Exception ex)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            proc.Dispose();
            return new ElevationLaunchOutcome(ElevationStartResult.Failed($"Could not connect to elevated helper: {ex.Message}"));
        }
    }
}
