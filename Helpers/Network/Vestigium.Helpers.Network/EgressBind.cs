using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Vestigium.Helpers.Network;

/// <summary>
/// Optional egress pin shared by echo, trace, and DNS.
/// Index 0 or omitted leaves the stack to choose. Index 0 is never rewritten to 1.
/// A source address, when set, must belong to the chosen interface.
/// </summary>
internal static class EgressBind
{
    internal const int UnicastIf = 31;
    internal const int SoBindToDevice = 25;
    internal const int MacIpBoundIf = 25;
    internal const int MacIpv6BoundIf = 125;

    internal const int WindowsIpv6DontFrag = 14;
    internal const int LinuxIpv6MtuDiscover = 23;
    internal const int LinuxIpPmtuDiscDo = 2;
    internal const int LinuxIpv6DontFrag = 62;
    internal const int MacIpv6DontFrag = 62;

    public static bool IsPinned(int interfaceIndex, string? sourceAddress)
        => interfaceIndex >= 1 || !string.IsNullOrWhiteSpace(sourceAddress);

    public static void Validate(int interfaceIndex, string? sourceAddress)
    {
        if (interfaceIndex < 0)
        {
            NetworkLog.BindRejected(nameof(Validate), $"InterfaceIndex={interfaceIndex}");
            throw new ArgumentOutOfRangeException(nameof(interfaceIndex), "InterfaceIndex cannot be negative. Use 0 to let the stack choose.");
        }

        IPAddress? source = null;
        if (!string.IsNullOrWhiteSpace(sourceAddress))
        {
            if (!IPAddress.TryParse(sourceAddress.Trim(), out source))
            {
                NetworkLog.BindRejected(nameof(Validate), "SourceAddress is not an IP");
                throw new ArgumentException("SourceAddress must be an IPv4 or IPv6 address.", nameof(sourceAddress));
            }
        }

        if (interfaceIndex == 0)
        {
            if (source is null)
                return;
            if (!AddressLivesOnAnyAdapter(source))
            {
                NetworkLog.BindRejected(nameof(Validate), "SourceAddress is not assigned on this host");
                throw new ArgumentException("SourceAddress must belong to a local adapter.", nameof(sourceAddress));
            }

            return;
        }

        var nic = FindAdapter(interfaceIndex);
        if (nic is null)
        {
            NetworkLog.BindRejected(nameof(Validate), $"InterfaceIndex={interfaceIndex} is not present");
            throw new ArgumentOutOfRangeException(nameof(interfaceIndex), "InterfaceIndex does not match a local adapter.");
        }

        if (source is not null && !AddressLivesOn(nic, source))
        {
            NetworkLog.BindRejected(nameof(Validate), "SourceAddress is not assigned on the chosen adapter");
            throw new ArgumentException("SourceAddress must belong to the chosen interface.", nameof(sourceAddress));
        }
    }

    public static void Apply(Socket socket, int interfaceIndex, string? sourceAddress)
    {
        Validate(interfaceIndex, sourceAddress);
        if (!IsPinned(interfaceIndex, sourceAddress))
            return;

        if (!string.IsNullOrWhiteSpace(sourceAddress) && IPAddress.TryParse(sourceAddress.Trim(), out var source))
        {
            if (source.AddressFamily != socket.AddressFamily)
                throw new ArgumentException(
                    $"SourceAddress family ({source.AddressFamily}) does not match target family ({socket.AddressFamily}).",
                    nameof(sourceAddress));

            if (!socket.IsBound)
                socket.Bind(new IPEndPoint(source, 0));
        }

        if (interfaceIndex < 1)
            return;

        var nic = FindAdapter(interfaceIndex);
        if (nic is null)
            return;

        if (OperatingSystem.IsWindows())
        {
            var family = socket.AddressFamily;
            if (family == AddressFamily.InterNetworkV6)
            {
                // Windows IPV6_UNICAST_IF expects host byte order (R-03).
                socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)UnicastIf, interfaceIndex);
            }
            else
            {
                // Windows IP_UNICAST_IF expects network byte order (R-03).
                var packed = IPAddress.HostToNetworkOrder(interfaceIndex);
                socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)UnicastIf, packed);
            }

            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Span<byte> idxBytes = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(idxBytes, interfaceIndex);
            if (socket.AddressFamily == AddressFamily.InterNetworkV6)
                socket.SetRawSocketOption(41 /* IPPROTO_IPV6 */, MacIpv6BoundIf, idxBytes);
            else
                socket.SetRawSocketOption(0 /* IPPROTO_IP */, MacIpBoundIf, idxBytes);

            return;
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                var name = Encoding.ASCII.GetBytes(nic.Name + "\0");
                socket.SetSocketOption(SocketOptionLevel.Socket, (SocketOptionName)SoBindToDevice, name);
                return;
            }
            catch (SocketException)
            {
                // Older Linux kernels require CAP_NET_RAW for SO_BINDTODEVICE; fall back to binding the adapter's address.
                if (!socket.IsBound)
                {
                    var fallback = FindAdapterAddress(nic, socket.AddressFamily);
                    if (fallback is not null)
                        socket.Bind(new IPEndPoint(fallback, 0));
                }
            }
        }
    }

    public static void ApplyDontFragment(Socket socket, AddressFamily family, bool dontFragment)
    {
        if (family == AddressFamily.InterNetwork)
        {
            socket.DontFragment = dontFragment;
            return;
        }

        if (family != AddressFamily.InterNetworkV6)
            return;

        var val = dontFragment ? 1 : 0;
        if (OperatingSystem.IsWindows())
        {
            socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)WindowsIpv6DontFrag, val);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Span<byte> valBytes = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(valBytes, val);
            socket.SetRawSocketOption(41 /* IPPROTO_IPV6 */, MacIpv6DontFrag, valBytes);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)LinuxIpv6DontFrag, val);
            }
            catch (SocketException)
            {
            }

            if (dontFragment)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)LinuxIpv6MtuDiscover, LinuxIpPmtuDiscDo);
                }
                catch (SocketException)
                {
                }
            }
        }
    }

    internal static IPAddress? FindAdapterAddress(NetworkInterface nic, AddressFamily family)
    {
        IPAddress? fallback = null;
        foreach (var uni in nic.GetIPProperties().UnicastAddresses)
        {
            if (uni.Address.AddressFamily != family)
                continue;
            if (family == AddressFamily.InterNetworkV6 && uni.Address.IsIPv6LinkLocal)
            {
                fallback ??= uni.Address;
                continue;
            }

            return uni.Address;
        }

        return fallback;
    }

    internal static IPAddress? ResolveSourceAddress(int interfaceIndex, string? sourceAddress, AddressFamily family)
    {
        if (!string.IsNullOrWhiteSpace(sourceAddress) && IPAddress.TryParse(sourceAddress.Trim(), out var parsed))
        {
            if (parsed.AddressFamily != family)
                throw new ArgumentException(
                    $"SourceAddress family ({parsed.AddressFamily}) does not match target family ({family}).",
                    nameof(sourceAddress));
            return parsed;
        }

        if (interfaceIndex >= 1)
        {
            var nic = FindAdapter(interfaceIndex);
            if (nic is not null)
                return FindAdapterAddress(nic, family);
        }

        return null;
    }

    internal static NetworkInterface? FindAdapter(int index)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (TryGetInterfaceIndex(nic, out var idx) && idx == index)
                return nic;
        }

        return null;
    }

    internal static bool TryGetInterfaceIndex(NetworkInterface nic, out int index)
    {
        try
        {
            var v4 = nic.GetIPProperties().GetIPv4Properties();
            if (v4 is not null && v4.Index > 0)
            {
                index = v4.Index;
                return true;
            }
        }
        catch (NetworkInformationException)
        {
        }
        catch (PlatformNotSupportedException)
        {
        }

        try
        {
            var v6 = nic.GetIPProperties().GetIPv6Properties();
            if (v6 is not null && v6.Index > 0)
            {
                index = v6.Index;
                return true;
            }
        }
        catch (NetworkInformationException)
        {
        }
        catch (PlatformNotSupportedException)
        {
        }

        index = 0;
        return false;
    }

    internal static bool AddressLivesOnAnyAdapter(IPAddress source)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (AddressLivesOn(nic, source))
                return true;
        }

        return false;
    }

    internal static bool AddressLivesOn(NetworkInterface nic, IPAddress source)
    {
        foreach (var uni in nic.GetIPProperties().UnicastAddresses)
        {
            if (uni.Address.Equals(source))
                return true;
            if (source.IsIPv4MappedToIPv6 && uni.Address.Equals(source.MapToIPv4()))
                return true;
            if (uni.Address.IsIPv4MappedToIPv6 && uni.Address.MapToIPv4().Equals(source))
                return true;
        }

        return false;
    }
}
