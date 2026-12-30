using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Vestigium.Helpers.Network;

internal static class NeighborResolve
{
    private const int MibIpNetRow2Size = 88;
    private const ushort AfInet = 2;
    private const ushort AfInet6 = 23;

    internal static string? FormatMac(byte[]? bytes, int length)
    {
        if (bytes is null || length < 6 || bytes.Length < 6)
            return null;
        var allZero = true;
        for (var i = 0; i < 6; i++)
            if (bytes[i] != 0) { allZero = false; break; }
        if (allZero)
            return null;
        return $"{bytes[0]:X2}:{bytes[1]:X2}:{bytes[2]:X2}:{bytes[3]:X2}:{bytes[4]:X2}:{bytes[5]:X2}";
    }

    public static string? Resolve(IPAddress address)
        => ResolveWithInfo(address).Mac;

    public static (string? Mac, int? InterfaceIndex, bool AccessDenied) ResolveWithInfo(IPAddress address)
    {
        if (!OperatingSystem.IsWindows())
            return (null, null, false);

        // MIB_IPNET_ROW2 layout (88 bytes total, matching NetworkWindowsTables):
        // 0..27:  SOCKADDR_INET Address (28 bytes)
        // 28..31: NET_IFINDEX InterfaceIndex (4 bytes)
        // 32..39: NET_LUID InterfaceLuid (8 bytes)
        // 40..71: UCHAR PhysicalAddress[32] (32 bytes)
        // 72..75: ULONG PhysicalAddressLength (4 bytes)
        // 76..79: NL_NEIGHBOR_STATE State (4 bytes)
        // 80:     Flags (1 byte)
        // 84..87: ReachabilityTime (4 bytes)
        var row = Marshal.AllocHGlobal(MibIpNetRow2Size);
        try
        {
            for (var i = 0; i < MibIpNetRow2Size; i++)
                Marshal.WriteByte(row, i, 0);

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                Marshal.WriteInt16(row, 0, (short)AfInet);
                var bytes = address.GetAddressBytes();
                Marshal.Copy(bytes, 0, row + 4, 4);
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                Marshal.WriteInt16(row, 0, (short)AfInet6);
                var bytes = address.GetAddressBytes();
                Marshal.Copy(bytes, 0, row + 8, 16);
                Marshal.WriteInt32(row, 24, (int)address.ScopeId);
            }
            else
            {
                return (null, null, false);
            }

            // Pick best interface index if possible.
            var bestIf = FindBestInterfaceIndex(address);
            if (bestIf > 0)
                Marshal.WriteInt32(row, 28, bestIf);

            var status = ResolveIpNetEntry2(row, IntPtr.Zero);
            if (status == 5) // ERROR_ACCESS_DENIED
                return (null, null, true);
            if (status != 0)
                return (null, null, false);

            var ifIndex = Marshal.ReadInt32(row, 28);
            var physLen = Marshal.ReadInt32(row, 72);
            if (physLen < 6 || physLen > 32)
                return (null, ifIndex > 0 ? ifIndex : null, false);

            var macBytes = new byte[6];
            Marshal.Copy(row + 40, macBytes, 0, 6);
            if (macBytes.All(b => b == 0))
                return (null, ifIndex > 0 ? ifIndex : null, false);

            var mac = $"{macBytes[0]:X2}:{macBytes[1]:X2}:{macBytes[2]:X2}:{macBytes[3]:X2}:{macBytes[4]:X2}:{macBytes[5]:X2}";
            return (mac, ifIndex > 0 ? ifIndex : null, false);
        }
        finally
        {
            Marshal.FreeHGlobal(row);
        }
    }

    private static int FindBestInterfaceIndex(IPAddress address)
    {
        try
        {
            var routes = NetworkWindowsTables.GetRoutes(
                address.AddressFamily == AddressFamily.InterNetworkV6 ? RouteFamily.Pv6 : RouteFamily.Pv4);
            var bestPrefix = -1;
            var bestIdx = 0;
            var targetText = address.ToString();
            foreach (var r in routes)
            {
                if (r.InterfaceIndex is not > 0)
                    continue;
                if (SubnetEngine.Contains($"{r.Destination}/{r.PrefixLength}", targetText) && r.PrefixLength > bestPrefix)
                {
                    bestPrefix = r.PrefixLength;
                    bestIdx = r.InterfaceIndex.Value;
                }
            }
            return bestIdx;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int ResolveIpNetEntry2(IntPtr row, IntPtr sourceAddress);
}
