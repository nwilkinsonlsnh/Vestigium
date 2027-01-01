using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Vestigium.Helpers.Network;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

/// <summary>PR20 TestSuite cases for TCP and UDP statistics that the first PR20 tests did not cover.</summary>
[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR20ProtocolStatisticsCoverageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pr20-snmp-cov-" + Guid.NewGuid().ToString("N"));

    public PR20ProtocolStatisticsCoverageTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "proc", "net"));
        NetworkTestHooks.ProcRoot = _root;
    }

    public void Dispose()
    {
        NetworkTestHooks.Reset();
        try
        {
            foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string SnmpPath => Path.Combine(_root, "proc", "net", "snmp");
    private string Snmp6Path => Path.Combine(_root, "proc", "net", "snmp6");
    private void WriteSnmp(string content) => File.WriteAllText(SnmpPath, content);
    private void WriteSnmp6(string content) => File.WriteAllText(Snmp6Path, content);
    private static Lazy<LinuxProtocolTables> Tables() => new(NetworkLinuxProtocolStatistics.Read);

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
    public void PR20_U01_deconstruct_and_init_only_nullable_counters()
    {
        var tcp = new TcpStatisticsSnapshot(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var (accepted, initiated, cumulative, current, failed, reset, received, sent, errors) = tcp;
        Assert.Equal((1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L, 9L), (accepted, initiated, cumulative, current, failed, reset, received, sent, errors));

        var udp = new UdpStatisticsSnapshot(1, 2, 3, 4);
        var (udpReceived, udpSent, discarded, udpErrors) = udp;
        Assert.Equal((1L, 2L, 3L, 4L), (udpReceived, udpSent, discarded, udpErrors));

        foreach (var type in new[] { typeof(TcpStatisticsSnapshot), typeof(UdpStatisticsSnapshot) })
        {
            var property = type.GetProperty(nameof(TcpStatisticsSnapshot.NullableCounters))!;
            Assert.True(property.CanWrite);
            var setter = property.SetMethod!;
            Assert.Contains(typeof(IsExternalInit), setter.ReturnParameter.GetRequiredCustomModifiers());
        }

        foreach (var type in new[] { typeof(TcpStatisticsCounters), typeof(UdpStatisticsCounters) })
            Assert.All(type.GetProperties(), p => Assert.Equal(typeof(long?), p.PropertyType));

        // A snapshot changed with `with` and an explicit NullableCounters keeps the explicit values.
        var changed = tcp with { NullableCounters = new TcpStatisticsCounters { ConnectionsAccepted = null, ResetConnections = 0 } };
        Assert.Null(changed.NullableCounters.ConnectionsAccepted);
        Assert.Equal(0, changed.NullableCounters.ResetConnections);
        Assert.Equal(1, changed.ConnectionsAccepted);
    }

    [Fact]
    public void PR20_U02_linux_tcp_all_unsupported_connection_counters_use_the_table()
    {
        WriteSnmp(Snmp);
        var fake = new FakeTcp { UnsupportedAccepted = true, UnsupportedInitiated = true, UnsupportedCumulative = true };
        var snap = NetworkStackEngine.ReadTcp(fake, linux: true, Tables());
        Assert.NotNull(snap);
        Assert.Equal(22, snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(11, snap.NullableCounters.ConnectionsInitiated);
        Assert.Equal(33, snap.NullableCounters.CumulativeConnections);
        Assert.Equal(22, snap.ConnectionsAccepted);
        Assert.Equal(11, snap.ConnectionsInitiated);
        Assert.Equal(33, snap.CumulativeConnections);
        // Other counters keep the .NET values.
        Assert.Equal(4, snap.NullableCounters.CurrentConnections);
        Assert.Equal(5, snap.NullableCounters.FailedConnectionAttempts);
        Assert.Equal(6, snap.NullableCounters.ResetConnections);
        Assert.Equal(7, snap.NullableCounters.SegmentsReceived);
        Assert.Equal(8, snap.NullableCounters.SegmentsSent);
        Assert.Equal(9, snap.NullableCounters.ErrorsReceived);

        // The same Tcp table serves IPv6; the columns are not added together.
        var snap6 = NetworkStackEngine.ReadTcp(fake, linux: true, Tables());
        Assert.Equal(33, snap6!.NullableCounters.CumulativeConnections);
    }

    [Fact]
    public void PR20_U02_linux_cumulative_connections_overflow_is_null()
    {
        WriteSnmp("Tcp: ActiveOpens PassiveOpens CurrEstab\nTcp: " + long.MaxValue + " 5 1\n");
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedAccepted = true, UnsupportedInitiated = true, UnsupportedCumulative = true }, linux: true, Tables());
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.CumulativeConnections);
        Assert.Equal(0, snap.CumulativeConnections);
        Assert.Equal(5, snap.NullableCounters.ConnectionsAccepted);
    }

    [Fact]
    public void PR20_U03_linux_udp_other_counters_come_from_dotnet()
    {
        WriteSnmp(Snmp);
        WriteSnmp6(Snmp6);
        var v4 = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true }, linux: true, ipv4: true, Tables());
        Assert.Equal(1, v4!.NullableCounters.DatagramsReceived);
        Assert.Equal(2, v4.NullableCounters.DatagramsSent);
        Assert.Equal(4, v4.NullableCounters.IncomingDatagramsWithErrors);
        Assert.Equal(9, v4.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(9, v4.IncomingDatagramsDiscarded);

        var v6 = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true, Received = 30, Sent = 40 }, linux: true, ipv4: false, Tables());
        Assert.Equal(30, v6!.NullableCounters.DatagramsReceived);
        Assert.Equal(40, v6.NullableCounters.DatagramsSent);
        Assert.Equal(4, v6.NullableCounters.IncomingDatagramsWithErrors);
        Assert.Equal(6, v6.NullableCounters.IncomingDatagramsDiscarded);
    }

    [Fact]
    public void PR20_U04_other_read_error_makes_only_that_counter_null()
    {
        WriteSnmp(Snmp);
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { FailReset = true }, linux: true, Tables());
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.ResetConnections);
        Assert.Equal(0, snap.ResetConnections);
        // A non-PlatformNotSupported error does not use the Linux fallback (EstabResets is 44).
        Assert.Equal(1, snap.NullableCounters.ConnectionsAccepted);
        Assert.Equal(7, snap.NullableCounters.SegmentsReceived);
    }

    [Fact]
    public void PR20_U05_missing_files_leave_only_fallback_counters_null()
    {
        var tables = Tables();
        var tcp = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedAccepted = true }, linux: true, tables);
        Assert.NotNull(tcp);
        Assert.Null(tcp!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(2, tcp.NullableCounters.ConnectionsInitiated);

        var udp6 = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true }, linux: true, ipv4: false, tables);
        Assert.NotNull(udp6);
        Assert.Null(udp6!.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(1, udp6.NullableCounters.DatagramsReceived);

        Assert.Null(NetworkStackEngine.ReadTcp(null, linux: true, Tables()));
        Assert.Null(NetworkStackEngine.ReadUdp(null, linux: true, ipv4: true, Tables()));
    }

    [Fact]
    public void PR20_U05_unreadable_file_does_not_throw()
    {
        WriteSnmp(Snmp);
        if (OperatingSystem.IsWindows())
            return;
        File.SetUnixFileMode(SnmpPath, UnixFileMode.None);
        try
        {
            File.ReadAllText(SnmpPath);
            return; // Running as a user that ignores file modes (for example root).
        }
        catch (UnauthorizedAccessException) { }

        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedAccepted = true }, linux: true, Tables());
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(4, snap.NullableCounters.CurrentConnections);
    }

    [Fact]
    public void PR20_U05_short_rows_non_numeric_values_and_mismatched_rows()
    {
        // Short value row: later columns are missing.
        WriteSnmp("Tcp: ActiveOpens PassiveOpens CurrEstab InSegs\nTcp: 11 22\n");
        var snap = NetworkStackEngine.ReadTcp(null, linux: true, Tables());
        Assert.NotNull(snap);
        Assert.Equal(22, snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(11, snap.NullableCounters.ConnectionsInitiated);
        Assert.Null(snap.NullableCounters.CurrentConnections);
        Assert.Null(snap.NullableCounters.SegmentsReceived);

        // Non-numeric value: only that column is unavailable.
        WriteSnmp("Tcp: ActiveOpens PassiveOpens CurrEstab\nTcp: 11 n/a 5\n");
        snap = NetworkStackEngine.ReadTcp(null, linux: true, Tables());
        Assert.Null(snap!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(11, snap.NullableCounters.ConnectionsInitiated);
        Assert.Null(snap.NullableCounters.CumulativeConnections);
        Assert.Equal(5, snap.NullableCounters.CurrentConnections);

        // Mismatched row label: the Tcp table is not read.
        WriteSnmp("Tcp: ActiveOpens PassiveOpens\nUdp: 11 22\n");
        Assert.Null(NetworkStackEngine.ReadTcp(null, linux: true, Tables()));

        // Header without its value row.
        WriteSnmp("Tcp: ActiveOpens PassiveOpens\n");
        Assert.Null(NetworkStackEngine.ReadTcp(null, linux: true, Tables()));
    }

    [Fact]
    public void PR20_U05_reordered_columns_are_read_by_name()
    {
        WriteSnmp("Tcp: CurrEstab PassiveOpens InSegs ActiveOpens\nTcp: 5 22 66 11\nUdp: RcvbufErrors OutDatagrams InDatagrams InErrors\nUdp: 9 200 100 7\n");
        WriteSnmp6("Udp6RcvbufErrors 6\nUdp6InErrors 5\nUdp6OutDatagrams 4\nUdp6InDatagrams 3\n");
        var tcp = NetworkStackEngine.ReadTcp(null, linux: true, Tables());
        Assert.Equal(22, tcp!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(11, tcp.NullableCounters.ConnectionsInitiated);
        Assert.Equal(33, tcp.NullableCounters.CumulativeConnections);
        Assert.Equal(5, tcp.NullableCounters.CurrentConnections);
        Assert.Equal(66, tcp.NullableCounters.SegmentsReceived);

        var udp4 = NetworkStackEngine.ReadUdp(null, linux: true, ipv4: true, Tables());
        Assert.Equal(100, udp4!.NullableCounters.DatagramsReceived);
        Assert.Equal(200, udp4.NullableCounters.DatagramsSent);
        Assert.Equal(9, udp4.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(7, udp4.NullableCounters.IncomingDatagramsWithErrors);

        var udp6 = NetworkStackEngine.ReadUdp(null, linux: true, ipv4: false, Tables());
        Assert.Equal(3, udp6!.NullableCounters.DatagramsReceived);
        Assert.Equal(4, udp6.NullableCounters.DatagramsSent);
        Assert.Equal(6, udp6.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(5, udp6.NullableCounters.IncomingDatagramsWithErrors);
    }

    [Fact]
    public void PR20_U06_whole_object_failure_fills_every_counter_from_tables()
    {
        WriteSnmp(Snmp);
        WriteSnmp6(Snmp6);
        var tcp = NetworkStackEngine.ReadTcp(null, linux: true, Tables());
        Assert.Equal(22, tcp!.NullableCounters.ConnectionsAccepted);
        Assert.Equal(11, tcp.NullableCounters.ConnectionsInitiated);
        Assert.Equal(33, tcp.NullableCounters.CumulativeConnections);
        Assert.Equal(5, tcp.NullableCounters.CurrentConnections);
        Assert.Equal(33, tcp.NullableCounters.FailedConnectionAttempts);
        Assert.Equal(44, tcp.NullableCounters.ResetConnections);
        Assert.Equal(66, tcp.NullableCounters.SegmentsReceived);
        Assert.Equal(77, tcp.NullableCounters.SegmentsSent);
        Assert.Equal(99, tcp.NullableCounters.ErrorsReceived);

        var udp4 = NetworkStackEngine.ReadUdp(null, linux: true, ipv4: true, Tables());
        Assert.Equal(100, udp4!.NullableCounters.DatagramsReceived);
        Assert.Equal(200, udp4.NullableCounters.DatagramsSent);
        Assert.Equal(9, udp4.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(7, udp4.NullableCounters.IncomingDatagramsWithErrors);

        // IPv6 does not borrow the IPv4 UDP values when snmp6 is missing.
        File.Delete(Snmp6Path);
        Assert.Null(NetworkStackEngine.ReadUdp(null, linux: true, ipv4: false, Tables()));
    }

    [Fact]
    public void PR20_U07_macos_mapping_does_not_read_linux_files()
    {
        // Tables that would change the values if they were read.
        WriteSnmp(Snmp);
        var reads = 0;
        var tables = new Lazy<LinuxProtocolTables>(() => { reads++; return NetworkLinuxProtocolStatistics.Read(); });
        var snap = NetworkStackEngine.ReadTcp(new FakeTcp { UnsupportedReset = true }, linux: false, tables);
        Assert.NotNull(snap);
        Assert.Null(snap!.NullableCounters.ResetConnections);
        Assert.Equal(1, snap.NullableCounters.ConnectionsAccepted);
        Assert.Equal(2, snap.NullableCounters.ConnectionsInitiated);
        Assert.Equal(3, snap.NullableCounters.CumulativeConnections);

        var missing = NetworkStackEngine.ReadTcp(null, linux: false, tables);
        Assert.Null(missing);
        var udp = NetworkStackEngine.ReadUdp(new FakeUdp { UnsupportedDiscarded = true }, linux: false, ipv4: true, tables);
        Assert.NotNull(udp);
        Assert.Null(udp!.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(1, udp.NullableCounters.DatagramsReceived);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void PR20_U08_windows_mapping_keeps_previous_behavior()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var stats = NetworkHelper.GetStatistics();
        foreach (var tcp in new[] { stats.TcpIPv4, stats.TcpIPv6 })
        {
            if (tcp is null)
                continue;
            Assert.Equal(tcp.ConnectionsAccepted, tcp.NullableCounters.ConnectionsAccepted);
            Assert.Equal(tcp.ConnectionsInitiated, tcp.NullableCounters.ConnectionsInitiated);
            Assert.Equal(tcp.CumulativeConnections, tcp.NullableCounters.CumulativeConnections);
            Assert.Equal(tcp.CurrentConnections, tcp.NullableCounters.CurrentConnections);
            Assert.Equal(tcp.FailedConnectionAttempts, tcp.NullableCounters.FailedConnectionAttempts);
            Assert.Equal(tcp.ResetConnections, tcp.NullableCounters.ResetConnections);
            Assert.Equal(tcp.SegmentsReceived, tcp.NullableCounters.SegmentsReceived);
            Assert.Equal(tcp.SegmentsSent, tcp.NullableCounters.SegmentsSent);
            Assert.Equal(tcp.ErrorsReceived, tcp.NullableCounters.ErrorsReceived);
        }
        Assert.NotNull(stats.TcpIPv4);

        foreach (var udp in new[] { stats.UdpIPv4, stats.UdpIPv6 })
        {
            if (udp is null)
                continue;
            Assert.Equal(udp.DatagramsReceived, udp.NullableCounters.DatagramsReceived);
            Assert.Equal(udp.DatagramsSent, udp.NullableCounters.DatagramsSent);
            Assert.Equal(udp.IncomingDatagramsDiscarded, udp.NullableCounters.IncomingDatagramsDiscarded);
            Assert.Equal(udp.IncomingDatagramsWithErrors, udp.NullableCounters.IncomingDatagramsWithErrors);
        }

        // The Windows mapping still reads every counter in one call, so one unsupported counter fails the whole snapshot,
        // and GetStatistics turns that failure into a null snapshot.
        var mapTcp = typeof(NetworkStackEngine).GetMethod("MapTcp", BindingFlags.NonPublic | BindingFlags.Static, [typeof(TcpStatistics)])!;
        var mapped = (TcpStatisticsSnapshot)mapTcp.Invoke(null, [new FakeTcp()])!;
        Assert.Equal(1, mapped.ConnectionsAccepted);
        var ex = Assert.Throws<TargetInvocationException>(() => mapTcp.Invoke(null, [new FakeTcp { UnsupportedAccepted = true }]));
        Assert.IsType<PlatformNotSupportedException>(ex.InnerException);

        var mapUdp = typeof(NetworkStackEngine).GetMethod("MapUdp", BindingFlags.NonPublic | BindingFlags.Static, [typeof(UdpStatistics)])!;
        var mappedUdp = (UdpStatisticsSnapshot)mapUdp.Invoke(null, [new FakeUdp()])!;
        Assert.Equal(3, mappedUdp.IncomingDatagramsDiscarded);
        ex = Assert.Throws<TargetInvocationException>(() => mapUdp.Invoke(null, [new FakeUdp { UnsupportedDiscarded = true }]));
        Assert.IsType<PlatformNotSupportedException>(ex.InnerException);
    }

    [Fact]
    public void PR20_U09_live_statistics_keep_ip_icmp_and_combined_families()
    {
        NetworkTestHooks.ProcRoot = null;
        var stats = NetworkHelper.GetStatistics();
        Assert.NotNull(stats.IpIPv4);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(stats.TcpIPv6 is null && stats.TcpIPv4 is not null, stats.CombinedFamilies);
            if (stats.TcpIPv6 is not null && stats.TcpIPv4 is not null && OperatingSystem.IsLinux())
            {
                // Linux shares the cumulative TCP counters between IPv4 and IPv6.
                Assert.Equal(stats.TcpIPv4.NullableCounters.ConnectionsAccepted, stats.TcpIPv6.NullableCounters.ConnectionsAccepted);
            }
        }

        if (OperatingSystem.IsLinux())
        {
            Assert.NotNull(stats.TcpIPv4);
            Assert.NotNull(stats.UdpIPv4);
            if (System.Net.Sockets.Socket.OSSupportsIPv6)
            {
                Assert.NotNull(stats.UdpIPv6);
                Assert.NotNull(stats.UdpIPv6!.NullableCounters.IncomingDatagramsDiscarded);
            }
            Assert.NotNull(stats.IcmpIPv4);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.NotNull(stats.TcpIPv4);
            Assert.NotNull(stats.UdpIPv4);
            Assert.NotNull(stats.UdpIPv4!.NullableCounters.IncomingDatagramsDiscarded);
            Assert.Null(stats.TcpIPv4!.NullableCounters.ResetConnections);
            Assert.NotNull(stats.TcpIPv4.NullableCounters.ConnectionsAccepted);
        }
    }

    [Fact]
    public void PR20_U10_udp_json_round_trip_and_older_json()
    {
        var udp = new UdpStatisticsSnapshot(0, 5, 0, 6)
        {
            NullableCounters = new UdpStatisticsCounters { DatagramsReceived = 0, DatagramsSent = 5, IncomingDatagramsDiscarded = null, IncomingDatagramsWithErrors = 6 }
        };
        var back = JsonSerializer.Deserialize<UdpStatisticsSnapshot>(JsonSerializer.Serialize(udp))!;
        Assert.Equal(0, back.NullableCounters.DatagramsReceived);
        Assert.Null(back.NullableCounters.IncomingDatagramsDiscarded);
        Assert.Equal(6, back.NullableCounters.IncomingDatagramsWithErrors);

        var olderUdp = JsonSerializer.Deserialize<UdpStatisticsSnapshot>("""{"DatagramsReceived":8,"DatagramsSent":9,"IncomingDatagramsDiscarded":0,"IncomingDatagramsWithErrors":1}""")!;
        Assert.Equal(8, olderUdp.NullableCounters.DatagramsReceived);
        Assert.Equal(0, olderUdp.NullableCounters.IncomingDatagramsDiscarded);

        var tcp = new TcpStatisticsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0)
        {
            NullableCounters = new TcpStatisticsCounters { ConnectionsAccepted = null, ConnectionsInitiated = 0, ResetConnections = null }
        };
        var json = JsonSerializer.Serialize(tcp);
        Assert.Contains("\"ConnectionsAccepted\":null", json);
        var backTcp = JsonSerializer.Deserialize<TcpStatisticsSnapshot>(json)!;
        Assert.Null(backTcp.NullableCounters.ConnectionsAccepted);
        Assert.Equal(0, backTcp.NullableCounters.ConnectionsInitiated);
        Assert.Null(backTcp.NullableCounters.ResetConnections);

        var olderTcp = JsonSerializer.Deserialize<TcpStatisticsSnapshot>("""{"ConnectionsAccepted":5,"ConnectionsInitiated":6,"CumulativeConnections":11,"CurrentConnections":0,"FailedConnectionAttempts":0,"ResetConnections":2,"SegmentsReceived":0,"SegmentsSent":0,"ErrorsReceived":0}""")!;
        Assert.Equal(6, olderTcp.NullableCounters.ConnectionsInitiated);
        Assert.Equal(11, olderTcp.NullableCounters.CumulativeConnections);
        Assert.Equal(2, olderTcp.NullableCounters.ResetConnections);
    }

    internal sealed class FakeTcp : TcpStatistics
    {
        public bool UnsupportedAccepted { get; init; }
        public bool UnsupportedInitiated { get; init; }
        public bool UnsupportedCumulative { get; init; }
        public bool UnsupportedReset { get; init; }
        public bool FailReset { get; init; }
        public override long ConnectionsAccepted => UnsupportedAccepted ? throw new PlatformNotSupportedException() : 1;
        public override long ConnectionsInitiated => UnsupportedInitiated ? throw new PlatformNotSupportedException() : 2;
        public override long CumulativeConnections => UnsupportedCumulative ? throw new PlatformNotSupportedException() : 3;
        public override long CurrentConnections => 4;
        public override long ErrorsReceived => 9;
        public override long FailedConnectionAttempts => 5;
        public override long MaximumConnections => 0;
        public override long MaximumTransmissionTimeout => 0;
        public override long MinimumTransmissionTimeout => 0;
        public override long ResetConnections => UnsupportedReset ? throw new PlatformNotSupportedException() : FailReset ? throw new InvalidOperationException("read failed") : 6;
        public override long ResetsSent => 0;
        public override long SegmentsReceived => 7;
        public override long SegmentsResent => 0;
        public override long SegmentsSent => 8;
    }

    internal sealed class FakeUdp : UdpStatistics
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
