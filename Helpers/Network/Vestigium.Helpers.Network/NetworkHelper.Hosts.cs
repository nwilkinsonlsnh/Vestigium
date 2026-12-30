using System.Net;
using System.Net.Sockets;
using System.Numerics;

namespace Vestigium.Helpers.Network;

public static partial class NetworkHelper
{
    public const int HostListCap = 1024;
    public const int MaxHostPageSize = 65536;

    public static IReadOnlyList<string> HostsFromPrefix(string cidr)
    {
        var block = DescribePrefix(cidr);
        if (block.FirstUsable is null || block.LastUsable is null)
            return [];

        var start = ToInt(IPAddress.Parse(block.FirstUsable));
        var end = ToInt(IPAddress.Parse(block.LastUsable));
        var count = end - start + 1;
        if (count > HostListCap)
            throw new ArgumentOutOfRangeException(nameof(cidr), $"Prefix expands to {count} hosts. Cap is {HostListCap}.");

        var hosts = new string[(int)count];
        for (var i = 0; i < hosts.Length; i++)
            hosts[i] = ToIp(block.Family, start + i).ToString();
        return hosts;
    }

    public static HostPage HostsFromPrefix(string cidr, BigInteger offset, int count)
    {
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        if (count is < 1 or > MaxHostPageSize)
            throw new ArgumentOutOfRangeException(nameof(count), $"Count must be between 1 and {MaxHostPageSize}.");

        var block = DescribePrefix(cidr);
        if (block.FirstUsable is null || block.LastUsable is null)
            return new HostPage($"{block.Network}/{block.PrefixLength}", offset, BigInteger.Zero, [], false);

        var start = ToInt(IPAddress.Parse(block.FirstUsable));
        var end = ToInt(IPAddress.Parse(block.LastUsable));
        var total = end - start + 1;
        if (offset >= total)
            return new HostPage($"{block.Network}/{block.PrefixLength}", offset, total, [], false);

        var remaining = total - offset;
        var take = (int)BigInteger.Min(remaining, count);
        var hosts = new string[take];
        var cursor = start + offset;
        for (var i = 0; i < take; i++)
            hosts[i] = ToIp(block.Family, cursor + i).ToString();

        var hasMore = offset + take < total;
        return new HostPage($"{block.Network}/{block.PrefixLength}", offset, total, hosts, hasMore);
    }

    public static PrefixPlan PlanByHosts(string parentCidr, BigInteger minimumHosts, SubnetQuery? query = null)
        => SubnetEngine.PlanByHosts(parentCidr, minimumHosts, query);

    public static PrefixPlan PlanByNetworks(string parentCidr, BigInteger minimumNetworks, SubnetQuery? query = null)
        => SubnetEngine.PlanByNetworks(parentCidr, minimumNetworks, query);

    public static PrefixPlan PackVlsm(string parentCidr, IReadOnlyList<BigInteger> hostNeeds, SubnetQuery? query = null)
        => SubnetEngine.PackVlsm(parentCidr, hostNeeds, query);

    private static BigInteger ToInt(IPAddress address)
        => new(address.GetAddressBytes(), isUnsigned: true, isBigEndian: true);

    private static IPAddress ToIp(AddressFamily family, BigInteger value)
    {
        var width = family == AddressFamily.InterNetwork ? 4 : 16;
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (bytes.Length > width)
            bytes = bytes[^width..];
        else if (bytes.Length < width)
        {
            var padded = new byte[width];
            bytes.CopyTo(padded.AsSpan(width - bytes.Length));
            bytes = padded;
        }

        return new IPAddress(bytes);
    }
}
