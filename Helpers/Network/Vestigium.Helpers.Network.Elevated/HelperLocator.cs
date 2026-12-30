using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network.Elevated;

internal static class HelperLocator
{
    public const string HostAssemblyName = "Vestigium.Helpers.Network.Elevated.Host";

    public static string GetCurrentRid()
    {
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new PlatformNotSupportedException($"Unsupported CPU architecture: {RuntimeInformation.OSArchitecture}")
        };

        if (OperatingSystem.IsWindows())
            return $"win-{arch}";
        if (OperatingSystem.IsLinux())
            return $"linux-{arch}";
        if (OperatingSystem.IsMacOS())
            return $"osx-{arch}";

        throw new PlatformNotSupportedException("Unsupported operating system.");
    }

    public static string GetHelperExecutableName(string? rid = null)
    {
        var effectiveRid = rid ?? GetCurrentRid();
        return effectiveRid.StartsWith("win-", StringComparison.OrdinalIgnoreCase)
            ? $"{HostAssemblyName}.exe"
            : HostAssemblyName;
    }

    public static string? Locate(ElevationOptions options, out bool isSetcap, string? ridOverride = null)
    {
        isSetcap = false;
        var rid = ridOverride ?? GetCurrentRid();
        var exeName = GetHelperExecutableName(rid);

        // R-15 / R-20: Optional root-owned setcap directory on Linux.
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(options.SetcapHelperDirectory))
        {
            var setcapDir = Path.GetFullPath(options.SetcapHelperDirectory);
            if (PeerCheck.IsRootOwnedSafeDirectory(setcapDir))
            {
                var setcapCandidate = Path.Combine(setcapDir, exeName);
                if (File.Exists(setcapCandidate))
                {
                    EnsureExecutableBitOnUnix(setcapCandidate);
                    isSetcap = true;
                    return setcapCandidate;
                }
            }
        }

        // R-20: Only search elevated/<rid>/ beside the application. Never PATH or NuGet cache.
        var baseDir = string.IsNullOrWhiteSpace(options.HelperBaseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(options.HelperBaseDirectory);

        var candidate = Path.Combine(baseDir, "elevated", rid, exeName);
        if (!File.Exists(candidate))
            return null;

        EnsureExecutableBitOnUnix(candidate);
        return candidate;
    }

    public static void EnsureExecutableBitOnUnix(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & UnixFileMode.UserExecute) == 0)
            {
                File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Root-owned setcap helper may not be chmod-able by normal user; that's expected.
        }
        catch (IOException)
        {
            // Best-effort; launch will surface any real permission issue.
        }
    }
}
