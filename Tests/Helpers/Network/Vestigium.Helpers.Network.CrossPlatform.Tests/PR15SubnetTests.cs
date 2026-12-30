using System.Numerics;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15SubnetTests
{
    [Fact]
    public void PR15_U08_Limited_PlanByNetworks_and_PlanByHosts_report_Unused()
    {
        var plan = NetworkHelper.PlanByNetworks("10.0.0.0/24", 3, new SubnetQuery { LimitToRequested = true });
        Assert.Equal(26, plan.ChildPrefix);
        Assert.Equal(new BigInteger(3), plan.TotalNetworks);
        Assert.Equal(3, plan.Networks.Count);
        Assert.Single(plan.Unused);
        Assert.Equal("10.0.0.192", plan.Unused[0].Network);
        Assert.Equal(26, plan.Unused[0].PrefixLength);

        var hostPlan = NetworkHelper.PlanByHosts("10.0.0.0/24", 50, new SubnetQuery { NetworkCount = 2 });
        Assert.Equal(new BigInteger(2), hostPlan.TotalNetworks);
        Assert.Equal(2, hostPlan.Networks.Count);
        Assert.NotEmpty(hostPlan.Unused);

        Assert.Throws<InvalidOperationException>(() =>
            NetworkHelper.PlanByHosts("10.0.0.0/24", 50, new SubnetQuery { NetworkCount = 10 }));
    }

    [Fact]
    public void PR15_U09_PackVlsm_in_order_records_alignment_gap_in_Unused()
    {
        // Request 10 hosts (/28 at .0-.15), then 50 hosts (/26 aligned to .64-.127) -> gap .16-.63 must be in Unused!
        var plan = NetworkHelper.PackVlsm("10.0.0.0/24", [10, 50], new SubnetQuery { PackLargestFirst = false });
        Assert.Equal(2, plan.Networks.Count);
        Assert.Equal("10.0.0.0", plan.Networks[0].Network);
        Assert.Equal("10.0.0.64", plan.Networks[1].Network);
        Assert.Contains(plan.Unused, u => u.Network == "10.0.0.16" && u.PrefixLength == 28);
        Assert.Contains(plan.Unused, u => u.Network == "10.0.0.32" && u.PrefixLength == 27);
    }

    [Fact]
    public void PR15_U10_HostsFromPrefix_paging_and_legacy_cap()
    {
        var page4 = NetworkHelper.HostsFromPrefix("10.0.0.0/16", 1000, 10);
        Assert.Equal(10, page4.Hosts.Count);
        Assert.True(page4.HasMore);
        Assert.Equal(new BigInteger(65534), page4.TotalHosts);

        var page6 = NetworkHelper.HostsFromPrefix("2001:db8::/64", BigInteger.Zero, 5);
        Assert.Equal(5, page6.Hosts.Count);
        Assert.True(page6.HasMore);
        Assert.Equal("2001:db8::", page6.Hosts[0]);

        Assert.Throws<ArgumentOutOfRangeException>(() => NetworkHelper.HostsFromPrefix("10.0.0.0/16"));
    }

    [Fact]
    public void PR15_U11_PtrHint_and_PtrZones_for_v4_and_v6()
    {
        var b8 = NetworkHelper.DescribePrefix("10.0.0.0/8");
        Assert.Equal("10.in-addr.arpa", b8.PtrHint);
        Assert.Equal(["10.in-addr.arpa"], b8.PtrZones);

        var b20 = NetworkHelper.DescribePrefix("10.1.0.0/20");
        Assert.Equal("1.10.in-addr.arpa", b20.PtrHint);
        Assert.Equal(16, b20.PtrZones.Count);
        Assert.Equal("0.1.10.in-addr.arpa", b20.PtrZones[0]);
        Assert.Equal("15.1.10.in-addr.arpa", b20.PtrZones[^1]);

        var b32 = NetworkHelper.DescribePrefix("2001:db8::/32");
        Assert.Equal("8.b.d.0.1.0.0.2.ip6.arpa", b32.PtrHint);
        Assert.Equal(["8.b.d.0.1.0.0.2.ip6.arpa"], b32.PtrZones);

        var b33 = NetworkHelper.DescribePrefix("2001:db8::/33");
        Assert.Equal("8.b.d.0.1.0.0.2.ip6.arpa", b33.PtrHint);
        Assert.Equal(8, b33.PtrZones.Count);
        Assert.Equal("0.8.b.d.0.1.0.0.2.ip6.arpa", b33.PtrZones[0]);
    }

    [Fact]
    public void PR15_U12_Non_contiguous_dotted_mask_throws_ArgumentException()
    {
        Assert.Throws<ArgumentException>(() => NetworkHelper.DescribePrefix("10.0.0.1", "255.0.255.0"));
    }

    [Fact]
    public void PR15_U13_Ipv6_fields_and_BigInteger_plan_counts()
    {
        var b = NetworkHelper.DescribePrefix("2001:db8::/48");
        Assert.Equal("ffff:ffff:ffff::", b.SubnetMask);
        Assert.Equal("::ffff:ffff:ffff:ffff:ffff", b.WildcardMask);
        Assert.Null(b.Broadcast);
        Assert.Equal(TraditionalClass.None, b.TraditionalClass);
        Assert.Equal("2001:db8:0:ffff:ffff:ffff:ffff:ffff", b.LastAddress);

        var hugeHosts = new BigInteger(int.MaxValue) * 4;
        var plan = NetworkHelper.PlanByHosts("2001:db8::/48", hugeHosts, new SubnetQuery { MaxList = 4 });
        Assert.True(plan.TotalNetworks > 0);
        Assert.Equal(4, plan.Networks.Count);
    }
}
