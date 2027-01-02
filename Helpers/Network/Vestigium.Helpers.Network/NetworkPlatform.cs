namespace Vestigium.Helpers.Network;

internal enum NetworkPlatformKind
{
    Windows,
    Linux,
    MacOS,
    Unknown
}

internal static class NetworkPlatform
{
    public static NetworkPlatformKind Current =>
        OperatingSystem.IsWindows() ? NetworkPlatformKind.Windows :
        OperatingSystem.IsLinux() ? NetworkPlatformKind.Linux :
        OperatingSystem.IsMacOS() ? NetworkPlatformKind.MacOS :
        NetworkPlatformKind.Unknown;

    public static T Dispatch<T>(
        Func<T> windows,
        Func<T> linux,
        Func<T> macos,
        Func<T> unknown)
        => Dispatch(Current, windows, linux, macos, unknown);

    internal static T Dispatch<T>(
        NetworkPlatformKind kind,
        Func<T> windows,
        Func<T> linux,
        Func<T> macos,
        Func<T> unknown)
        => kind switch
        {
            NetworkPlatformKind.Windows => windows(),
            NetworkPlatformKind.Linux => linux(),
            NetworkPlatformKind.MacOS => macos(),
            _ => unknown()
        };
}
