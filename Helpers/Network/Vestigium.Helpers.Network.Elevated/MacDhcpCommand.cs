using System.Diagnostics;
using System.Net.NetworkInformation;

namespace Vestigium.Helpers.Network.Elevated;

internal static class MacDhcpCommand
{
    public const string IpconfigPath = "/usr/sbin/ipconfig";

    public static string? ResolveVerifiedInterfaceName(string adapterName, IEnumerable<string>? systemInterfaces = null)
    {
        if (string.IsNullOrWhiteSpace(adapterName) || adapterName.Length > 64)
            return null;

        var candidates = systemInterfaces ?? NetworkInterface.GetAllNetworkInterfaces().Select(n => n.Name);
        var matched = candidates.FirstOrDefault(n => string.Equals(n, adapterName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(matched))
            return null;

        foreach (var ch in matched)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
                return null;
        }

        return matched;
    }

    public static ProcessStartInfo BuildStartInfo(string verifiedInterfaceName, bool release)
    {
        var psi = new ProcessStartInfo
        {
            FileName = IpconfigPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("set");
        psi.ArgumentList.Add(verifiedInterfaceName);
        psi.ArgumentList.Add(release ? "NONE" : "DHCP");
        return psi;
    }

    public static async Task<NetworkActionResult> ExecuteAsync(string adapterName, bool release, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS())
            return new NetworkActionResult(NetworkActionStatus.NotSupported, adapterName, "macOS-only DHCP command.");

        var verified = ResolveVerifiedInterfaceName(adapterName);
        if (verified is null)
            return new NetworkActionResult(NetworkActionStatus.NotApplicable, adapterName, $"Interface '{adapterName}' was not found on this machine.");

        if (!File.Exists(IpconfigPath))
            return new NetworkActionResult(NetworkActionStatus.NotSupported, verified, $"{IpconfigPath} is not available.");

        var psi = BuildStartInfo(verified, release);
        using var proc = Process.Start(psi);
        if (proc is null)
            return new NetworkActionResult(NetworkActionStatus.Failed, verified, "Could not start /usr/sbin/ipconfig.");

        var stdErrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var stderr = (await stdErrTask.ConfigureAwait(false)).Trim();

        if (proc.ExitCode == 0)
        {
            var detail = release
                ? $"DHCP lease released on {verified} via /usr/sbin/ipconfig set {verified} NONE."
                : $"DHCP lease renewed on {verified} via /usr/sbin/ipconfig set {verified} DHCP.";
            return new NetworkActionResult(NetworkActionStatus.Succeeded, verified, detail);
        }

        return new NetworkActionResult(
            NetworkActionStatus.Failed,
            verified,
            string.IsNullOrEmpty(stderr) ? $"/usr/sbin/ipconfig exited with code {proc.ExitCode}." : stderr);
    }
}
