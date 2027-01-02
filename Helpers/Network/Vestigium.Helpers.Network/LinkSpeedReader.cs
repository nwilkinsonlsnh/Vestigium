using System.Globalization;
using System.Net.NetworkInformation;

namespace Vestigium.Helpers.Network;

/// <summary>Reads an adapter's link speed in bits per second. Returns <c>null</c> when the speed is unknown.</summary>
internal static class LinkSpeedReader
{
    internal const string LinuxSysfsRoot = "/sys/class/net";
    private const long BitsPerMegabit = 1_000_000;
    private const long LinuxUnknownMbps = uint.MaxValue;

    internal static long? Read(NetworkInterface nic)
        => Read(NetworkPlatform.Current, nic.Name, LinuxSysfsRoot, File.ReadAllText, () => nic.Speed);

    internal static long? Read(
        NetworkPlatformKind platform,
        string interfaceName,
        string sysfsRoot,
        Func<string, string> readFile,
        Func<long> readRuntimeSpeed)
    {
        if (platform == NetworkPlatformKind.Linux)
        {
            // Do not fall back to NetworkInterface.Speed: on Linux it can report the unsigned unknown value as a speed.
            try
            {
                return ParseLinux(readFile(Path.Combine(sysfsRoot, interfaceName, "speed")));
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        try
        {
            return Normalize(readRuntimeSpeed());
        }
        catch (NetworkInformationException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            // PlatformNotSupportedException derives from NotSupportedException.
            return null;
        }
    }

    internal static long? ParseLinux(string text)
    {
        var value = text.Trim();
        if (value.Length == 0)
            return null;

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (i == 0 && c == '-')
                continue;
            if (c is < '0' or > '9')
                return null;
        }

        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mbps))
            return null;
        if (mbps <= 0 || mbps == LinuxUnknownMbps || mbps > long.MaxValue / BitsPerMegabit)
            return null;
        return mbps * BitsPerMegabit;
    }

    internal static long? Normalize(long speed) => speed > 0 ? speed : null;

    internal static long? NormalizeUnsigned(ulong speed)
        => speed is > 0 and <= long.MaxValue ? (long)speed : null;
}
