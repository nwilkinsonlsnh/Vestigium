using System.Net.NetworkInformation;
using System.Text.Json;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR20ProtocolStatisticsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pr20-snmp-" + Guid.NewGuid().ToString("N"));

    public PR20ProtocolStatisticsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "proc", "net"));
        NetworkTestHooks.ProcRoot = _root;
    }

    public void Dispose()
    {
        NetworkTestHooks.Reset();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private void WriteSnmp(string content)
        => File.WriteAllText(Path.Combine(_root, "proc", "net", "snmp"), content);

    private void WriteSnmp6(string content)
        => File.WriteAllText(Path.Combine(_root, "proc", "net", "snmp6"), content);

    private const string Snmp = """
        Ip: Forwarding DefaultTTL InReceives
        Ip: 1 64 10
        Tcp: RtoAlgorithm RtoMin RtoMax MaxConn ActiveOpens PassiveOpens AttemptFails EstabResets CurrEstab InSegs OutSegs RetransSegs InErrs OutRsts InCsumErrors
        Tcp: 1 200 120000 -1 11 22 33 44 5 66 77 8 99 1 0
        Udp: InDatagrams NoPorts InErrors OutDatagrams RcvbufErrors SndbufErrors InCsumErrors IgnoredMulti MemErrors
        Udp: 100 1 7 200 9 0 0 0 0
        """;

    private const string Snmp6 = """
        Udp6InDatagrams 3
        Udp6OutDatagrams 4
        Udp6InErrors 5
        Udp6RcvbufErrors 6
        """;

    [Fact]
    public void PR20_U01_existing_snapshot_constructors_and_nullable_counters()
    {
        var tcp = new TcpStatisticsSnapshot(1, 2, 3, 4, 5, 6, 7, 8, 9);
        Assert.Equal(1, tcp.ConnectionsAccepted);
        Assert.Equal(1, tcp.NullableCounters.ConnectionsAccepted);
        Assert.Equal(6, tcp.NullableCounters.ResetConnections);
        var udp = new UdpStatisticsSnapshot(1, 2, 3, 4);
        Assert.Equal(3, udp.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(typeof(long), typeof(TcpStatisticsSnapshot).GetProperty(nameof(TcpStatisticsSnapshot.ConnectionsAccepted))!.PropertyType);
        Assert.Equal(typeof(long), typeof(UdpStatisticsSnapshot).GetProperty(nameof(UdpStatisticsSnapshot.IncomingDatagramsDiscarded))!.PropertyType);
    }

    [Fact]
    public void PR20_U02_linux_tcp_fallback_fills_unsupported_counters()
    {
        WriteSnmp(Snmp);
        var tables = new Lazy<LinuxProtocolTables>(NetworkLinuxProtocolStatistics.Read);
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedAccepted = true }, linux: true, tables);
        Assert.NotNull(snap);
        Assert.Equal(22, snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(2, snap.NullableCounters.ConnectionsInitiated);
        Assert.Equal(3, snap.NullableCounters.CumulativeConnections);
        Assert.Equal(4, snap.NullableCounters.CurrentConnections);
        Assert.Equal(22, snap.ConnectionsAccepted);
    }

    [Fact]
    public void PR20_U03_linux_udp_discarded_uses_family_specific_fallback()
    {
        WriteSnmp(Snmp);
        WriteSnmp6(Snmp6);
        var tables = new Lazy<LinuxProtocolTables>(NetworkLinuxProtocolStatistics.Read);
        var v4 = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true }, linux: true, ipv4: true, tables);
        var v6 = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true, Received = 3, Sent = 4 }, linux: true, ipv4: false, tables);
        Assert.Equal(9, v4!.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(6, v6!.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(1, v4.NullableCounters.DatagramsReceived);
        Assert.Equal(3, v6.NullableCounters.DatagramsReceived);
    }

    [Fact]
    public void PR20_U04_missing_fallback_is_null_and_zero_stays_zero()
    {
        WriteSnmp("Tcp: CurrEstab InSegs\nTcp: 0 8\n");
        var tables = new Lazy<LinuxProtocolTables>(NetworkLinuxProtocolStatistics.Read);
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedAccepted = true, Current = 0 }, linux: true, tables);
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(0, snap.NullableCounters.CurrentConnections);
        Assert.Equal(7, snap.NullableCounters.SegmentsReceived);
    }

    [Fact]
    public void PR20_U05_malformed_linux_tables_do_not_throw()
    {
        WriteSnmp("not a table\nTcp: ActiveOpens PassiveOpens\nUdp: nope\n");
        WriteSnmp6("Udp6InDatagrams nope\n");
        var tables = new Lazy<LinuxProtocolTables>(NetworkLinuxProtocolStatistics.Read);
        var snap = NetworkStackEngine.ReadTcp(null, linux: true, tables);
        Assert.Null(snap);
        var udp = NetworkStackEngine.ReadUdp(null, linux: true, ipv4: true, tables);
        Assert.Null(udp);
    }

    [Fact]
    public void PR20_U06_linux_object_failure_uses_platform_tables()
    {
        WriteSnmp(Snmp);
        WriteSnmp6(Snmp6);
        var tables = new Lazy<LinuxProtocolTables>(NetworkLinuxProtocolStatistics.Read);
        var tcp = NetworkStackEngine.ReadTcp(null, linux: true, tables);
        var udp6 = NetworkStackEngine.ReadUdp(null, linux: true, ipv4: false, tables);
        Assert.Equal(22, tcp!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(3, udp6!.NullableCounters.DatagramsReceived);
        Assert.Equal(6, udp6.NullableCounters.IncomingDatagramsDiscarded);
    }

    [Fact]
    public void PR20_U07_macos_unsupported_reset_is_null_only()
    {
        var tables = new Lazy<LinuxProtocolTables>(() => new LinuxProtocolTables());
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedReset = true }, linux: false, tables);
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.ResetConnections);
        Assert.Equal(1, snap.NullableCounters.ConnectionsAccepted);
        Assert.Equal(0, snap.ResetConnections);
    }

    [Fact]
    public void PR20_U09_live_statistics_follow_the_platform()
    {
        NetworkTestHooks.ProcRoot = null;
        var stats = NetworkHelper.GetStatistics();
        if (OperatingSystem.IsLinux())
        {
            Assert.NotNull(stats.TcpIPv4);
            Assert.NotNull(stats.UdpIPv4);
            Assert.NotNull(stats.TcpIPv4!.NullableCounters.ConnectionsAccepted);
            Assert.NotNull(stats.UdpIPv4!.NullableCounters.IncomingDatagramsDiscarded);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.NotNull(stats.TcpIPv4);
            Assert.NotNull(stats.UdpIPv4);
            Assert.Null(stats.TcpIPv4!.NullableCounters.ResetConnections);
        }
        else if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(stats.TcpIPv4);
        }
    }

    [Fact]
    public void PR20_U10_json_round_trip_keeps_null_and_zero()
    {
        var snap = new TcpStatisticsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0)
        {
            NullableCounters = new TcpStatisticsCounters { ConnectionsAccepted = null, CurrentConnections = 0 }
        };
        var json = JsonSerializer.Serialize(snap);
        var back = JsonSerializer.Deserialize<TcpStatisticsSnapshot>(json)!;
        Assert.Null(back.NullableCounters.ConnectionsAccepted);
        Assert.Equal(0, back.NullableCounters.CurrentConnections);

        var older = JsonSerializer.Deserialize<TcpStatisticsSnapshot>("""{"ConnectionsAccepted":5,"ConnectionsInitiated":0,"CumulativeConnections":0,"CurrentConnections":0,"FailedConnectionAttempts":0,"ResetConnections":0,"SegmentsReceived":0,"SegmentsSent":0,"ErrorsReceived":0}""")!;
        Assert.Equal(5, older.NullableCounters.ConnectionsAccepted);
    }

    private sealed class FakeTcp : TcpStatistics
    {
        public bool UnsupportedAccepted { get; init; }
        public bool UnsupportedReset { get; init; }
        public long Current { get; init; } = 4;
        public override long ConnectionsAccepted => UnsupportedAccepted ? throw new PlatformNotSupportedException() : 1;
        public override long ConnectionsInitiated => 2;
        public override long CumulativeConnections => 3;
        public override long CurrentConnections => Current;
        public override long ErrorsReceived => 9;
        public override long FailedConnectionAttempts => 5;
        public override long MaximumConnections => 0;
        public override long MaximumTransmissionTimeout => 0;
        public override long MinimumTransmissionTimeout => 0;
        public override long ResetConnections => UnsupportedReset ? throw new PlatformNotSupportedException() : 6;
        public override long ResetsSent => 0;
        public override long SegmentsReceived => 7;
        public override long SegmentsResent => 0;
        public override long SegmentsSent => 8;
    }

    private sealed class FakeUdp : UdpStatistics
    {
        public bool UnsupportedDiscarded { get; init; }
        public long Received { get; init; } = 1;
        public long Sent { get; init; } = 2;
        public override long DatagramsReceived => Received;
        public override long DatagramsSent => Sent;
        public override long IncomingDatagramsDiscarded => UnsupportedDiscarded ? throw new PlatformNotSupportedException() : 3;
        public override long IncomingDatagramsWithErrors => 4;
        public override int UdpListeners => 0;
    }
}
