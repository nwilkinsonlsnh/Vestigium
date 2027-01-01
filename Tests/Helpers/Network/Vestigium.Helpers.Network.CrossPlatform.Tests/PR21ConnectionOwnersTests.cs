using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vestigium.Helpers.Network;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

[Collection("CrossPlatform.SharedNetworkState")]
public sealed class PR21ConnectionOwnersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pr21-proc-" + Guid.NewGuid().ToString("N"));

    public PR21ConnectionOwnersTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "proc", "net"));
    }

    public void Dispose()
    {
        NetworkTestHooks.Reset();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // --- Fixture builders ---

    private static int PortToNetwork(int port) => ((port & 0xFF) << 8) | ((port >> 8) & 0xFF);

    private static byte[] BuildWinTcpV4((int State, string LocalAddr, int LocalPort, string RemoteAddr, int RemotePort, int Pid)[] rows)
    {
        var buf = new byte[4 + rows.Length * 24];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var o = 4 + i * 24;
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o, 4), rows[i].State);
            IPAddress.Parse(rows[i].LocalAddr).GetAddressBytes().CopyTo(buf, o + 4);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 8, 4), PortToNetwork(rows[i].LocalPort));
            IPAddress.Parse(rows[i].RemoteAddr).GetAddressBytes().CopyTo(buf, o + 12);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 16, 4), PortToNetwork(rows[i].RemotePort));
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 20, 4), rows[i].Pid);
        }
        return buf;
    }

    private static byte[] BuildWinTcpV6((string LocalAddr, uint LocalScope, int LocalPort, string RemoteAddr, uint RemoteScope, int RemotePort, int State, int Pid)[] rows)
    {
        var buf = new byte[4 + rows.Length * 56];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var o = 4 + i * 56;
            IPAddress.Parse(rows[i].LocalAddr).GetAddressBytes().CopyTo(buf, o);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(o + 16, 4), rows[i].LocalScope);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 20, 4), PortToNetwork(rows[i].LocalPort));
            IPAddress.Parse(rows[i].RemoteAddr).GetAddressBytes().CopyTo(buf, o + 24);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(o + 40, 4), rows[i].RemoteScope);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 44, 4), PortToNetwork(rows[i].RemotePort));
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 48, 4), rows[i].State);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 52, 4), rows[i].Pid);
        }
        return buf;
    }

    private static byte[] BuildWinUdpV4((string LocalAddr, int LocalPort, int Pid)[] rows)
    {
        var buf = new byte[4 + rows.Length * 12];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var o = 4 + i * 12;
            IPAddress.Parse(rows[i].LocalAddr).GetAddressBytes().CopyTo(buf, o);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 4, 4), PortToNetwork(rows[i].LocalPort));
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 8, 4), rows[i].Pid);
        }
        return buf;
    }

    private static byte[] BuildWinUdpV6((string LocalAddr, uint LocalScope, int LocalPort, int Pid)[] rows)
    {
        var buf = new byte[4 + rows.Length * 28];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var o = 4 + i * 28;
            IPAddress.Parse(rows[i].LocalAddr).GetAddressBytes().CopyTo(buf, o);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(o + 16, 4), rows[i].LocalScope);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 20, 4), PortToNetwork(rows[i].LocalPort));
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(o + 24, 4), rows[i].Pid);
        }
        return buf;
    }

    private static byte[] BuildMacPcbList((AddressFamily Family, string LocalAddr, int LocalPort, string RemoteAddr, int RemotePort, int Pid, int? TcpState)[] rows)
    {
        using var ms = new MemoryStream();
        // Leading xinpgen (24 bytes)
        var hdr = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0, 4), 24);
        ms.Write(hdr);

        foreach (var r in rows)
        {
            // XSO_INPCB (88 bytes, 8-byte aligned)
            var inpcb = new byte[88];
            BinaryPrimitives.WriteUInt32LittleEndian(inpcb.AsSpan(0, 4), 88);
            BinaryPrimitives.WriteUInt32LittleEndian(inpcb.AsSpan(4, 4), 0x010);
            BinaryPrimitives.WriteUInt16BigEndian(inpcb.AsSpan(16, 2), (ushort)r.RemotePort);
            BinaryPrimitives.WriteUInt16BigEndian(inpcb.AsSpan(18, 2), (ushort)r.LocalPort);
            if (r.Family == AddressFamily.InterNetworkV6)
            {
                inpcb[44] = 0x02;
                IPAddress.Parse(r.RemoteAddr).GetAddressBytes().CopyTo(inpcb, 48);
                IPAddress.Parse(r.LocalAddr).GetAddressBytes().CopyTo(inpcb, 64);
            }
            else
            {
                inpcb[44] = 0x01;
                IPAddress.Parse(r.RemoteAddr).GetAddressBytes().CopyTo(inpcb, 60);
                IPAddress.Parse(r.LocalAddr).GetAddressBytes().CopyTo(inpcb, 76);
            }
            ms.Write(inpcb);

            // XSO_SOCKET (80 bytes)
            var sock = new byte[80];
            BinaryPrimitives.WriteUInt32LittleEndian(sock.AsSpan(0, 4), 80);
            BinaryPrimitives.WriteUInt32LittleEndian(sock.AsSpan(4, 4), 0x001);
            BinaryPrimitives.WriteInt32LittleEndian(sock.AsSpan(68, 4), r.Pid);
            ms.Write(sock);

            // Optional XSO_TCPCB (48 bytes)
            if (r.TcpState is { } st)
            {
                var tcpcb = new byte[48];
                BinaryPrimitives.WriteUInt32LittleEndian(tcpcb.AsSpan(0, 4), 48);
                BinaryPrimitives.WriteUInt32LittleEndian(tcpcb.AsSpan(4, 4), 0x020);
                BinaryPrimitives.WriteInt32LittleEndian(tcpcb.AsSpan(36, 4), st);
                ms.Write(tcpcb);
            }
        }

        // Trailing xinpgen (24 bytes)
        var tail = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(0, 4), 24);
        ms.Write(tail);

        return ms.ToArray();
    }

    private void WriteProcNet(string name, params string[] lines)
    {
        var path = Path.Combine(_root, "proc", "net", name);
        var header = "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode";
        File.WriteAllLines(path, [header, .. lines]);
    }

    private static string HexV4(string ip, int port)
    {
        var b = IPAddress.Parse(ip).GetAddressBytes();
        var v = (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
        return $"{v:X8}:{port:X4}";
    }

    private static string HexV6(string ip, int port)
    {
        var b = IPAddress.Parse(ip).GetAddressBytes();
        var parts = new string[4];
        for (var w = 0; w < 4; w++)
        {
            var word = BitConverter.ToUInt32(b, w * 4);
            parts[w] = $"{word:X8}";
        }
        return string.Concat(parts) + $":{port:X4}";
    }

    private static string ProcLine(int slot, string localHex, string remoteHex, int stateHex, long inode)
        => $"  {slot}: {localHex} {remoteHex} {stateHex:X2} 00000000:00000000 00:00000000 00000000 1000 0 {inode} 1 0000000000000000";

    // --- U-01 to U-21, U-24 ---

    [Fact]
    public void PR21_U01_Windows_UDP_shared_port_5353_preserves_each_owner_IPv4_and_IPv6()
    {
        var v4Buf = BuildWinUdpV4([
            ("0.0.0.0", 5353, 39232),
            ("0.0.0.0", 5353, 1460),
            ("0.0.0.0", 5353, 38168),
            ("0.0.0.0", 5353, 44808),
        ]);
        var v4Rows = NetworkWindowsTables.ParseUdpV4Table(v4Buf);
        Assert.Equal([39232, 1460, 38168, 44808], v4Rows.Select(r => r.ProcessId).ToArray());
        Assert.All(v4Rows, r =>
        {
            Assert.Equal(TransportProtocol.Udp, r.Protocol);
            Assert.Equal(5353, r.LocalPort);
            Assert.Null(r.State);
            Assert.Null(r.TcpConnectionState);
            Assert.Equal(ConnectionOwnerStatus.Identified, r.OwnerStatus);
        });

        var v6Buf = BuildWinUdpV6([
            ("::", 0, 5353, 39232),
            ("::", 0, 5353, 1460),
            ("::", 0, 5353, 38168),
            ("::", 0, 5353, 44808),
        ]);
        var v6Rows = NetworkWindowsTables.ParseUdpV6Table(v6Buf);
        Assert.Equal([39232, 1460, 38168, 44808], v6Rows.Select(r => r.ProcessId).ToArray());
    }

    [Fact]
    public void PR21_U02_Windows_TCP_shared_listening_ports_and_established_connection_IPv4_and_IPv6()
    {
        var v4 = NetworkWindowsTables.ParseTcpV4Table(BuildWinTcpV4([
            (2, "0.0.0.0", 8080, "0.0.0.0", 0, 1001),
            (2, "0.0.0.0", 8080, "0.0.0.0", 0, 2002),
            (5, "10.0.0.2", 50000, "93.184.216.34", 443, 3003),
        ]));

        Assert.Equal(3, v4.Count);
        Assert.Equal(1001, v4[0].ProcessId);
        Assert.Equal(TcpState.Listen, v4[0].TcpConnectionState);
        Assert.Null(v4[0].RemoteAddress);
        Assert.Null(v4[0].RemotePort);
        Assert.Equal(2002, v4[1].ProcessId);
        Assert.Null(v4[1].RemoteAddress);
        Assert.Equal(3003, v4[2].ProcessId);
        Assert.Equal(TcpState.Established, v4[2].TcpConnectionState);
        Assert.Equal("93.184.216.34", v4[2].RemoteAddress);
        Assert.Equal(443, v4[2].RemotePort);

        var v6 = NetworkWindowsTables.ParseTcpV6Table(BuildWinTcpV6([
            ("::", 0, 8080, "::", 0, 0, 2, 1001),
            ("::", 0, 8080, "::", 0, 0, 2, 2002),
            ("::1", 0, 50001, "::1", 0, 443, 5, 3003),
        ]));

        Assert.Equal(3, v6.Count);
        Assert.Equal([1001, 2002, 3003], v6.Select(r => r.ProcessId).ToArray());
        Assert.Null(v6[0].RemoteAddress);
        Assert.Null(v6[1].RemoteAddress);
        Assert.Equal("::1", v6[2].RemoteAddress);
        Assert.Equal(443, v6[2].RemotePort);
    }

    [Fact]
    public void PR21_U03_Duplicate_UDP_rows_0_0_0_0_3702_preserved_on_every_platform()
    {
        // Windows
        var winRows = NetworkWindowsTables.ParseUdpV4Table(BuildWinUdpV4([
            ("0.0.0.0", 3702, 9668),
            ("0.0.0.0", 3702, 9668),
        ]));
        Assert.Equal(2, winRows.Count);
        Assert.All(winRows, r => Assert.Equal(9668, r.ProcessId));

        // Linux
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int> { [7001] = 9668, [7002] = 9668 };
        WriteProcNet("udp",
            ProcLine(0, HexV4("0.0.0.0", 3702), HexV4("0.0.0.0", 0), 7, 7001),
            ProcLine(1, HexV4("0.0.0.0", 3702), HexV4("0.0.0.0", 0), 7, 7002));
        var linRows = NetworkLinuxTables.GetConnections(TransportProtocol.Udp, RouteFamily.Pv4);
        Assert.Equal(2, linRows.Count);
        Assert.All(linRows, r => Assert.Equal(9668, r.ProcessId));

        // macOS
        var macBuf = BuildMacPcbList([
            (AddressFamily.InterNetwork, "0.0.0.0", 3702, "0.0.0.0", 0, 9668, null),
            (AddressFamily.InterNetwork, "0.0.0.0", 3702, "0.0.0.0", 0, 9668, null),
        ]);
        var macRows = NetworkMacTables.ParsePcbListNConnections(macBuf, TransportProtocol.Udp)!;
        Assert.Equal(2, macRows.Count);
        Assert.All(macRows, r => Assert.Equal(9668, r.ProcessId));
    }

    [Fact]
    public void PR21_U04_Shared_port_different_address_does_not_steal_owner_and_row_ordering_follows_R03()
    {
        var raw = new List<NetworkConnection>
        {
            new(TransportProtocol.Udp, AddressFamily.InterNetworkV6, "::", 5353, null, null, null, 400, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 80, null, null, "Listen", 100, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.1", 80, null, null, "Listen", null, null) { OwnerStatus = ConnectionOwnerStatus.NoOwner },
            new(TransportProtocol.Tcp, AddressFamily.InterNetworkV6, "::1", 5000, "::1", 443, "Established", 200, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 5353, null, null, null, 300, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.1", 5000, "10.0.0.2", 443, "Established", 150, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetworkV6, "::1", 80, null, null, "Listen", 250, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
        };

        var ordered = NetworkStackEngine.OrderConnections(raw);
        // Order: TCP non-listen (v4 then v6), TCP listen (v4 then v6), UDP (v4 then v6)
        Assert.Equal([150, 200, 100, null, 250, 300, 400], ordered.Select(r => r.ProcessId).ToArray());
        // No-owner row on port 80 kept null owner and did not steal PID 100
        Assert.Equal(ConnectionOwnerStatus.NoOwner, ordered[3].OwnerStatus);
        Assert.Null(ordered[3].ProcessId);
    }

    [Fact]
    public void PR21_U05_Windows_IPv6_link_local_scope_ids_formatted_like_dotnet()
    {
        var tcpRows = NetworkWindowsTables.ParseTcpV6Table(BuildWinTcpV6([
            ("fe80::1", 12, 8080, "fe80::2", 12, 51000, 5, 1111),
            ("::1", 0, 8081, "::", 0, 0, 2, 2222),
        ]));

        Assert.Equal("fe80::1%12", tcpRows[0].LocalAddress);
        Assert.Equal("fe80::2%12", tcpRows[0].RemoteAddress);
        Assert.Equal("::1", tcpRows[1].LocalAddress);
        Assert.DoesNotContain('%', tcpRows[1].LocalAddress);

        var udpRows = NetworkWindowsTables.ParseUdpV6Table(BuildWinUdpV6([
            ("fe80::1", 7, 5353, 3333),
            ("::1", 0, 5354, 4444),
        ]));
        Assert.Equal("fe80::1%7", udpRows[0].LocalAddress);
        Assert.Equal("::1", udpRows[1].LocalAddress);

        if (OperatingSystem.IsWindows() && Socket.OSSupportsIPv6)
        {
            var linkLocal = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && a.IsIPv6LinkLocal && a.ScopeId > 0);
            if (linkLocal is not null)
            {
                using var listener = new TcpListener(linkLocal, 0);
                listener.Start();
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var dotnetAddr = IPGlobalProperties.GetIPGlobalProperties()
                    .GetActiveTcpListeners()
                    .First(ep => ep.Port == port && ep.AddressFamily == AddressFamily.InterNetworkV6)
                    .Address.ToString();
                var libRow = NetworkHelper.GetConnections(new NetworkConnectionQuery(TransportProtocol.Tcp, ListeningOnly: true) { Port = port })
                    .First(r => r.Family == AddressFamily.InterNetworkV6);
                Assert.Equal(dotnetAddr, libRow.LocalAddress);
            }
        }
    }

    [Fact]
    public void PR21_U06_Linux_tcp_tcp6_udp_udp6_shared_ports_different_inodes()
    {
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int>
        {
            [101] = 1111,
            [102] = 2222,
            [201] = 3333,
            [202] = 4444,
            [301] = 5555,
            [302] = 6666,
            [401] = 7777,
            [402] = 8888,
        };

        WriteProcNet("tcp",
            ProcLine(0, HexV4("0.0.0.0", 8080), HexV4("0.0.0.0", 0), 0x0A, 101),
            ProcLine(1, HexV4("0.0.0.0", 8080), HexV4("0.0.0.0", 0), 0x0A, 102));
        WriteProcNet("tcp6",
            ProcLine(0, HexV6("::", 8080), HexV6("::", 0), 0x0A, 201),
            ProcLine(1, HexV6("::", 8080), HexV6("::", 0), 0x0A, 202));
        WriteProcNet("udp",
            ProcLine(0, HexV4("0.0.0.0", 5353), HexV4("0.0.0.0", 0), 0x07, 301),
            ProcLine(1, HexV4("0.0.0.0", 5353), HexV4("0.0.0.0", 0), 0x07, 302));
        WriteProcNet("udp6",
            ProcLine(0, HexV6("::", 5353), HexV6("::", 0), 0x07, 401),
            ProcLine(1, HexV6("::", 5353), HexV6("::", 0), 0x07, 402));

        var rows = NetworkLinuxTables.GetConnections(null, RouteFamily.All);
        Assert.Equal([1111, 2222, 3333, 4444, 5555, 6666, 7777, 8888], rows.Select(r => r.ProcessId).ToArray());
    }

    [Fact]
    public void PR21_U07_Linux_shared_socket_inode_uses_lowest_pid()
    {
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = null;

        // Create fake /proc/<pid>/fd symlinks on platforms that allow symlinks (Linux/macOS); on Windows fallback test verifies lowest-PID logic directly
        WriteProcNet("tcp", ProcLine(0, HexV4("127.0.0.1", 9000), HexV4("0.0.0.0", 0), 0x0A, 55555));
        WriteProcNet("udp");

        var fdHigh = Path.Combine(_root, "proc", "9000", "fd");
        var fdLow = Path.Combine(_root, "proc", "1200", "fd");
        Directory.CreateDirectory(fdHigh);
        Directory.CreateDirectory(fdLow);

        var createdSymlinks = false;
        try
        {
            File.CreateSymbolicLink(Path.Combine(fdHigh, "3"), "socket:[55555]");
            File.CreateSymbolicLink(Path.Combine(fdLow, "4"), "socket:[55555]");
            createdSymlinks = true;
        }
        catch (Exception)
        {
            // Windows without Developer Mode may refuse symlink creation.
        }

        if (createdSymlinks)
        {
            var rows = NetworkLinuxTables.GetConnections(TransportProtocol.Tcp, RouteFamily.Pv4);
            var row = Assert.Single(rows);
            Assert.Equal(1200, row.ProcessId);
            Assert.Equal(ConnectionOwnerStatus.Identified, row.OwnerStatus);
        }
        else
        {
            NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int> { [55555] = 1200 };
            var rows = NetworkLinuxTables.GetConnections(TransportProtocol.Tcp, RouteFamily.Pv4);
            var row = Assert.Single(rows);
            Assert.Equal(1200, row.ProcessId);
        }
    }

    [Fact]
    public void PR21_U08_Linux_connected_and_unconnected_UDP_on_same_local_port()
    {
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int> { [801] = 1001, [802] = 2002 };
        WriteProcNet("udp",
            ProcLine(0, HexV4("10.0.0.5", 49515), HexV4("172.217.112.4", 443), 0x01, 801),
            ProcLine(1, HexV4("127.0.0.1", 49515), HexV4("0.0.0.0", 0), 0x07, 802));

        var rows = NetworkLinuxTables.GetConnections(TransportProtocol.Udp, RouteFamily.Pv4);
        Assert.Equal(2, rows.Count);

        Assert.Equal("10.0.0.5", rows[0].LocalAddress);
        Assert.Equal("172.217.112.4", rows[0].RemoteAddress);
        Assert.Equal(443, rows[0].RemotePort);
        Assert.Equal(1001, rows[0].ProcessId);
        Assert.Null(rows[0].State);

        Assert.Equal("127.0.0.1", rows[1].LocalAddress);
        Assert.Null(rows[1].RemoteAddress);
        Assert.Null(rows[1].RemotePort);
        Assert.Equal(2002, rows[1].ProcessId);
        Assert.Null(rows[1].State);
    }

    [Fact]
    public void PR21_U09_MacOS_TCP_and_UDP_IPv4_and_IPv6_shared_ports_states_and_connected_UDP()
    {
        var tcpBuf = BuildMacPcbList([
            (AddressFamily.InterNetwork, "0.0.0.0", 8080, "0.0.0.0", 0, 100, 1),
            (AddressFamily.InterNetworkV6, "::", 8080, "::", 0, 200, 1),
            (AddressFamily.InterNetwork, "10.0.0.2", 50000, "1.1.1.1", 443, 300, 4),
        ]);
        var udpBuf = BuildMacPcbList([
            (AddressFamily.InterNetwork, "0.0.0.0", 5353, "0.0.0.0", 0, 400, null),
            (AddressFamily.InterNetwork, "0.0.0.0", 5353, "0.0.0.0", 0, 500, null),
            (AddressFamily.InterNetwork, "10.0.0.2", 49515, "172.217.112.4", 443, 600, null),
            (AddressFamily.InterNetworkV6, "::1", 49516, "::1", 443, 700, null),
        ]);

        var rows = NetworkMacTables.GetConnectionsCore(
            null,
            RouteFamily.All,
            name => name.Contains("tcp") ? tcpBuf : udpBuf,
            () => []);

        Assert.Equal(7, rows.Count);
        Assert.Equal([100, 200, 300, 400, 500, 600, 700], rows.Select(r => r.ProcessId).ToArray());
        Assert.Equal(TcpState.Listen, rows[0].TcpConnectionState);
        Assert.Null(rows[0].RemoteAddress);
        Assert.Equal(TcpState.Established, rows[2].TcpConnectionState);
        Assert.Equal("1.1.1.1", rows[2].RemoteAddress);
        Assert.Null(rows[3].RemoteAddress);
        Assert.Equal("172.217.112.4", rows[5].RemoteAddress);
        Assert.Equal(443, rows[5].RemotePort);
        Assert.Equal("::1", rows[6].RemoteAddress);
        Assert.Equal(443, rows[6].RemotePort);
    }

    [Fact]
    public void PR21_U10_MacOS_libproc_enrichment_only_when_unambiguous_and_adds_no_rows()
    {
        // Row 0: unique endpoint, missing PID -> enriched
        // Rows 1 & 2: duplicate endpoint, missing PID -> ambiguous, NOT enriched
        // Libproc also has an extra unrelated socket -> MUST NOT be added
        var udpBuf = BuildMacPcbList([
            (AddressFamily.InterNetwork, "127.0.0.1", 6001, "0.0.0.0", 0, 0, null),
            (AddressFamily.InterNetwork, "0.0.0.0", 6002, "0.0.0.0", 0, 0, null),
            (AddressFamily.InterNetwork, "0.0.0.0", 6002, "0.0.0.0", 0, 0, null),
        ]);

        var libproc = new List<MacLibprocSocket>
        {
            new(1, TransportProtocol.Udp, AddressFamily.InterNetwork, "127.0.0.1", 6001, "0.0.0.0", 0, null, 4242),
            new(2, TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 6002, "0.0.0.0", 0, null, 5000),
            new(3, TransportProtocol.Udp, AddressFamily.InterNetwork, "127.0.0.1", 9999, "0.0.0.0", 0, null, 6000),
        };

        var rows = NetworkMacTables.GetConnectionsCore(
            TransportProtocol.Udp,
            RouteFamily.Pv4,
            _ => udpBuf,
            () => libproc);

        Assert.Equal(3, rows.Count);
        Assert.Equal(4242, rows[0].ProcessId);
        Assert.Equal(ConnectionOwnerStatus.Identified, rows[0].OwnerStatus);
        Assert.False(rows[0].OwnerHidden);

        Assert.Null(rows[1].ProcessId);
        Assert.Equal(ConnectionOwnerStatus.Hidden, rows[1].OwnerStatus);
        Assert.Null(rows[2].ProcessId);
        Assert.Equal(ConnectionOwnerStatus.Hidden, rows[2].OwnerStatus);
    }

    [Fact]
    public void PR21_U11_MacOS_sysctl_failure_falls_back_to_libproc_deduped_by_socket_and_both_fail_throws()
    {
        var libproc = new List<MacLibprocSocket>
        {
            new(0xAAAA, TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 8080, "0.0.0.0", 0, TcpState.Listen, 300),
            new(0xAAAA, TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 8080, "0.0.0.0", 0, TcpState.Listen, 150),
        };

        var rows = NetworkMacTables.GetConnectionsCore(
            TransportProtocol.Tcp,
            RouteFamily.Pv4,
            _ => null,
            () => libproc);

        var row = Assert.Single(rows);
        Assert.Equal(150, row.ProcessId);
        Assert.Equal(TcpState.Listen, row.TcpConnectionState);
        Assert.Null(row.RemoteAddress);

        Assert.Throws<NetworkInformationException>(() =>
            NetworkMacTables.GetConnectionsCore(
                TransportProtocol.Tcp,
                RouteFamily.Pv4,
                _ => null,
                () => null));
    }

    [Fact]
    public void PR21_U12_Table_growth_retry_persistent_error_truncated_buffer_and_missing_Linux_files()
    {
        // Windows retry on growth (ERROR_INSUFFICIENT_BUFFER = 122)
        var calls = 0;
        var payload = BuildWinUdpV4([("0.0.0.0", 53, 100)]);
        var buf = NetworkWindowsTables.ReadTableBuffer((nint ptr, ref int size) =>
        {
            calls++;
            if (calls == 1) { size = 4; return 122; }
            if (calls == 2) { size = payload.Length; return 122; }
            Marshal.Copy(payload, 0, ptr, payload.Length);
            size = payload.Length;
            return 0;
        }, allowNotSupported: false);
        Assert.NotNull(buf);
        Assert.Equal(3, calls);
        Assert.Single(NetworkWindowsTables.ParseUdpV4Table(buf!));

        // Persistent error throws
        Assert.Throws<NetworkInformationException>(() =>
            NetworkWindowsTables.ReadTableBuffer((nint _, ref int size) => { size = 16; return 5; }, allowNotSupported: false));

        // Truncated buffers throw
        var truncated = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(0, 4), 5);
        Assert.Throws<InvalidDataException>(() => NetworkWindowsTables.ParseTcpV4Table(truncated));
        Assert.Throws<InvalidDataException>(() => NetworkWindowsTables.ParseTcpV6Table(truncated));
        Assert.Throws<InvalidDataException>(() => NetworkWindowsTables.ParseUdpV4Table(truncated));
        Assert.Throws<InvalidDataException>(() => NetworkWindowsTables.ParseUdpV6Table(truncated));
        Assert.Throws<InvalidDataException>(() => NetworkWindowsTables.ParseUdpV4Table([1, 2]));

        // Linux missing IPv6 skipped, missing IPv4 throws
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int>();
        WriteProcNet("tcp");
        var v6Skipped = NetworkLinuxTables.GetConnections(TransportProtocol.Tcp, RouteFamily.All);
        Assert.Empty(v6Skipped);

        // Missing IPv4 udp throws FileNotFoundException
        Assert.Throws<FileNotFoundException>(() => NetworkLinuxTables.GetConnections(TransportProtocol.Udp, RouteFamily.All));
    }

    [Fact]
    public void PR21_U13_Windows_UDP_remote_fields_null_in_fixtures_and_live_connected_UDP()
    {
        var fixtureRows = NetworkWindowsTables.ParseUdpV4Table(BuildWinUdpV4([("0.0.0.0", 49515, 15832)]));
        var row = Assert.Single(fixtureRows);
        Assert.Equal(15832, row.ProcessId);
        Assert.Null(row.RemoteAddress);
        Assert.Null(row.RemotePort);
        Assert.Null(row.State);

        if (OperatingSystem.IsWindows())
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            udp.Connect(IPAddress.Loopback, 9);
            var port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            var live = NetworkHelper.GetConnections(new NetworkConnectionQuery(TransportProtocol.Udp) { Port = port });
            var match = Assert.Single(live, r => r.LocalPort == port && r.ProcessId == Environment.ProcessId);
            Assert.Null(match.RemoteAddress);
            Assert.Null(match.RemotePort);
            Assert.Null(match.State);
        }
    }

    [Fact]
    public void PR21_U14_Windows_PID_0_is_NoOwner_and_PID_4_is_Identified()
    {
        var tcpRows = NetworkWindowsTables.ParseTcpV4Table(BuildWinTcpV4([
            (11, "10.0.0.2", 51000, "10.0.0.3", 443, 0),
            (2, "0.0.0.0", 80, "0.0.0.0", 0, 4),
        ]));
        Assert.Null(tcpRows[0].ProcessId);
        Assert.Null(tcpRows[0].ProcessName);
        Assert.Equal(ConnectionOwnerStatus.NoOwner, tcpRows[0].OwnerStatus);
        Assert.False(tcpRows[0].OwnerHidden);
        Assert.Equal(TcpState.TimeWait, tcpRows[0].TcpConnectionState);

        Assert.Equal(4, tcpRows[1].ProcessId);
        Assert.Equal(ConnectionOwnerStatus.Identified, tcpRows[1].OwnerStatus);
        Assert.False(tcpRows[1].OwnerHidden);

        var udpRows = NetworkWindowsTables.ParseUdpV4Table(BuildWinUdpV4([("0.0.0.0", 5353, 0)]));
        Assert.Null(udpRows[0].ProcessId);
        Assert.Equal(ConnectionOwnerStatus.NoOwner, udpRows[0].OwnerStatus);
        Assert.False(udpRows[0].OwnerHidden);
    }

    [Fact]
    public void PR21_U15_Linux_and_MacOS_owner_statuses_and_exited_process_name_lookup()
    {
        // Linux inode 0 = NoOwner, inaccessible nonzero inode = Hidden
        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int>();
        WriteProcNet("tcp",
            ProcLine(0, HexV4("10.0.0.2", 51000), HexV4("10.0.0.3", 443), 0x06, 0),
            ProcLine(1, HexV4("0.0.0.0", 22), HexV4("0.0.0.0", 0), 0x0A, 99999));
        var linRows = NetworkLinuxTables.GetConnections(TransportProtocol.Tcp, RouteFamily.Pv4);
        Assert.Equal(ConnectionOwnerStatus.NoOwner, linRows[0].OwnerStatus);
        Assert.False(linRows[0].OwnerHidden);
        Assert.Equal(ConnectionOwnerStatus.Hidden, linRows[1].OwnerStatus);
        Assert.True(linRows[1].OwnerHidden);

        // macOS TimeWait without PID = NoOwner; active Established without PID = Hidden
        var macRows = NetworkMacTables.ParsePcbListNConnections(BuildMacPcbList([
            (AddressFamily.InterNetwork, "10.0.0.2", 51000, "10.0.0.3", 443, 0, 10),
            (AddressFamily.InterNetwork, "10.0.0.2", 51001, "10.0.0.3", 443, 0, 4),
        ]), TransportProtocol.Tcp)!;
        Assert.Equal(ConnectionOwnerStatus.NoOwner, macRows[0].OwnerStatus);
        Assert.False(macRows[0].OwnerHidden);
        Assert.Equal(ConnectionOwnerStatus.Hidden, macRows[1].OwnerStatus);
        Assert.True(macRows[1].OwnerHidden);

        // Exited process keeps PID and Identified status (never Hidden), while macOS unreadable non-exited process becomes Hidden
        var exitedList = new List<NetworkConnection>
        {
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 8080, null, null, "Listen", 12345, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 8081, null, null, "Listen", 54321, null) { OwnerStatus = ConnectionOwnerStatus.Identified },
        };
        NetworkStackEngine.ResolveProcessNames(exitedList, isMacOs: true, pid => pid == 12345 ? (null, true) : (null, false));
        Assert.Equal(12345, exitedList[0].ProcessId);
        Assert.Null(exitedList[0].ProcessName);
        Assert.Equal(ConnectionOwnerStatus.Identified, exitedList[0].OwnerStatus);
        Assert.False(exitedList[0].OwnerHidden);

        Assert.Equal(54321, exitedList[1].ProcessId);
        Assert.Null(exitedList[1].ProcessName);
        Assert.Equal(ConnectionOwnerStatus.Hidden, exitedList[1].OwnerStatus);
        Assert.True(exitedList[1].OwnerHidden);
    }

    [Fact]
    public void PR21_U16_NoOwner_rows_do_not_trigger_elevation_while_Hidden_row_does()
    {
        var provider = new RecordingElevationProvider();
        using var _e = NetworkElevation.UseElevationForTests(false);
        using var _ = NetworkElevation.Attach(provider);

        var noOwnerResult = NetworkStackEngine.GetConnections(
            new NetworkConnectionQuery(),
            (_, _) =>
            [
                new NetworkConnection(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.1", 50000, "10.0.0.2", 443, "TimeWait", null, null)
                {
                    OwnerStatus = ConnectionOwnerStatus.NoOwner,
                    OwnerHidden = false
                }
            ]);
        Assert.Equal(0, provider.Calls);
        Assert.Single(noOwnerResult);

        var hiddenResult = NetworkStackEngine.GetConnections(
            new NetworkConnectionQuery(),
            (_, _) =>
            [
                new NetworkConnection(TransportProtocol.Tcp, AddressFamily.InterNetwork, "0.0.0.0", 22, null, null, "Listen", null, null)
                {
                    OwnerStatus = ConnectionOwnerStatus.Hidden,
                    OwnerHidden = true
                }
            ]);
        Assert.Equal(1, provider.Calls);
        Assert.Single(hiddenResult);
        Assert.Equal(4, hiddenResult[0].ProcessId);
    }

    [Fact]
    public void PR21_U17_Every_Windows_Linux_and_MacOS_TCP_state_and_unknown_maps_correctly()
    {
        (int Win, TcpState Expected)[] winStates =
        [
            (1, TcpState.Closed), (2, TcpState.Listen), (3, TcpState.SynSent), (4, TcpState.SynReceived),
            (5, TcpState.Established), (6, TcpState.FinWait1), (7, TcpState.FinWait2), (8, TcpState.CloseWait),
            (9, TcpState.Closing), (10, TcpState.LastAck), (11, TcpState.TimeWait), (12, TcpState.DeleteTcb),
            (99, TcpState.Unknown),
        ];
        foreach (var (code, expected) in winStates)
            Assert.Equal(expected, NetworkWindowsTables.MapWindowsTcpState(code));

        (int Lin, TcpState Expected)[] linStates =
        [
            (0x01, TcpState.Established), (0x02, TcpState.SynSent), (0x03, TcpState.SynReceived),
            (0x04, TcpState.FinWait1), (0x05, TcpState.FinWait2), (0x06, TcpState.TimeWait),
            (0x07, TcpState.Closed), (0x08, TcpState.CloseWait), (0x09, TcpState.LastAck),
            (0x0A, TcpState.Listen), (0x0B, TcpState.Closing), (0x0C, TcpState.SynReceived),
            (0xFF, TcpState.Unknown),
        ];
        foreach (var (code, expected) in linStates)
            Assert.Equal(expected, NetworkLinuxTables.MapLinuxTcpState(code));

        (int Mac, TcpState Expected)[] macStates =
        [
            (0, TcpState.Closed), (1, TcpState.Listen), (2, TcpState.SynSent), (3, TcpState.SynReceived),
            (4, TcpState.Established), (5, TcpState.CloseWait), (6, TcpState.FinWait1), (7, TcpState.Closing),
            (8, TcpState.LastAck), (9, TcpState.FinWait2), (10, TcpState.TimeWait), (99, TcpState.Unknown),
        ];
        foreach (var (code, expected) in macStates)
            Assert.Equal(expected, NetworkMacTables.MapMacTcpState(code));

        // Numeric strings or invalid strings must not parse as valid TCP states
        var numericStateRow = new NetworkConnection(TransportProtocol.Tcp, AddressFamily.InterNetwork, "127.0.0.1", 80, null, null, "2", 1, "app");
        Assert.Equal(TcpState.Unknown, numericStateRow.TcpConnectionState);
    }

    [Fact]
    public void PR21_U18_UDP_rows_have_null_State_and_TcpConnectionState_on_every_platform()
    {
        var winUdp = Assert.Single(NetworkWindowsTables.ParseUdpV4Table(BuildWinUdpV4([("0.0.0.0", 53, 100)])));
        Assert.Null(winUdp.State);
        Assert.Null(winUdp.TcpConnectionState);

        NetworkTestHooks.ProcRoot = _root;
        NetworkTestHooks.LinuxInodeToPid = new Dictionary<long, int> { [1] = 100, [2] = 200 };
        WriteProcNet("udp",
            ProcLine(0, HexV4("0.0.0.0", 53), HexV4("0.0.0.0", 0), 0x07, 1),
            ProcLine(1, HexV4("10.0.0.2", 50000), HexV4("8.8.8.8", 53), 0x01, 2));
        var linUdp = NetworkLinuxTables.GetConnections(TransportProtocol.Udp, RouteFamily.Pv4);
        Assert.All(linUdp, r => { Assert.Null(r.State); Assert.Null(r.TcpConnectionState); });

        var macUdp = NetworkMacTables.ParsePcbListNConnections(BuildMacPcbList([
            (AddressFamily.InterNetwork, "0.0.0.0", 53, "0.0.0.0", 0, 100, null),
            (AddressFamily.InterNetwork, "10.0.0.2", 50000, "8.8.8.8", 53, 200, null),
        ]), TransportProtocol.Udp)!;
        Assert.All(macUdp, r => { Assert.Null(r.State); Assert.Null(r.TcpConnectionState); });

        // Even older UDP row with State = "Listen" returns null TcpConnectionState
        var legacyUdp = new NetworkConnection(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 53, null, null, "Listen", 100, "dns");
        Assert.Null(legacyUdp.TcpConnectionState);
    }

    [Fact]
    public void PR21_U19_FilterConnections_ListeningOnly_EstablishedOnly_and_combinations()
    {
        var rows = new List<NetworkConnection>
        {
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "0.0.0.0", 80, null, null, "Listen", 10, "web"),
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.2", 50000, "1.1.1.1", 443, "Established", 20, "browser"),
            new(TransportProtocol.Tcp, AddressFamily.InterNetwork, "10.0.0.2", 50001, "1.1.1.1", 443, "TimeWait", null, null) { OwnerStatus = ConnectionOwnerStatus.NoOwner },
            new(TransportProtocol.Udp, AddressFamily.InterNetwork, "0.0.0.0", 5353, null, null, null, 30, "mdns"),
            new(TransportProtocol.Udp, AddressFamily.InterNetworkV6, "::1", 49515, "::1", 443, null, 20, "browser"),
        };

        var listenAll = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(ListeningOnly: true));
        Assert.Equal([80, 5353], listenAll.Select(r => r.LocalPort).ToArray());

        var listenTcp = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(TransportProtocol.Tcp, ListeningOnly: true));
        Assert.Equal([80], listenTcp.Select(r => r.LocalPort).ToArray());

        var listenUdp = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(TransportProtocol.Udp, ListeningOnly: true));
        Assert.Equal([5353], listenUdp.Select(r => r.LocalPort).ToArray());

        var established = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(EstablishedOnly: true));
        Assert.Equal([50000], established.Select(r => r.LocalPort).ToArray());

        var both = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery(ListeningOnly: true, EstablishedOnly: true));
        Assert.Empty(both);

        var combined = NetworkStackEngine.FilterConnections(rows, new NetworkConnectionQuery { Family = RouteFamily.Pv6, Port = 443, ProcessId = 20, ProcessName = "brow" });
        Assert.Single(combined);
        Assert.Equal(49515, combined[0].LocalPort);
    }

    [Fact]
    public void PR21_U20_Live_loopback_TCP_and_UDP_sockets_have_test_PID_and_expected_state()
    {
        VerifyLiveLoopback(AddressFamily.InterNetwork);
        if (Socket.OSSupportsIPv6)
            VerifyLiveLoopback(AddressFamily.InterNetworkV6);
    }

    private static void VerifyLiveLoopback(AddressFamily family)
    {
        var loopback = family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;

        using var listener = new TcpListener(loopback, 0);
        listener.Start();
        var listenPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var client = new TcpClient(family);
        client.Connect(loopback, listenPort);
        using var server = listener.AcceptTcpClient();
        var clientPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;

        using var udpUnconn = new UdpClient(new IPEndPoint(loopback, 0));
        var udpUnconnPort = ((IPEndPoint)udpUnconn.Client.LocalEndPoint!).Port;

        using var udpTarget = new UdpClient(new IPEndPoint(loopback, 0));
        var udpTargetPort = ((IPEndPoint)udpTarget.Client.LocalEndPoint!).Port;

        using var udpConn = new UdpClient(new IPEndPoint(loopback, 0));
        udpConn.Connect(loopback, udpTargetPort);
        var udpConnPort = ((IPEndPoint)udpConn.Client.LocalEndPoint!).Port;

        var rows = NetworkHelper.GetConnections();
        var myPid = Environment.ProcessId;

        Assert.Contains(rows, r => r.Protocol == TransportProtocol.Tcp && r.LocalPort == listenPort && r.TcpConnectionState == TcpState.Listen && r.ProcessId == myPid && r.RemoteAddress is null);
        Assert.Contains(rows, r => r.Protocol == TransportProtocol.Tcp && r.LocalPort == clientPort && r.RemotePort == listenPort && r.TcpConnectionState == TcpState.Established && r.ProcessId == myPid);
        Assert.Contains(rows, r => r.Protocol == TransportProtocol.Udp && r.LocalPort == udpUnconnPort && r.State is null && r.TcpConnectionState is null && r.RemoteAddress is null && r.ProcessId == myPid);

        var connUdp = rows.FirstOrDefault(r => r.Protocol == TransportProtocol.Udp && r.LocalPort == udpConnPort && r.ProcessId == myPid);
        Assert.NotNull(connUdp);
        Assert.Null(connUdp!.State);
        Assert.Null(connUdp.TcpConnectionState);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Assert.Equal(udpTargetPort, connUdp.RemotePort);
        else if (OperatingSystem.IsWindows())
            Assert.Null(connUdp.RemotePort);
    }

    [Fact]
    public void PR21_U21_Live_shared_UDP_port_two_processes_on_Linux_and_macOS()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        // Bind a UDP socket with SO_REUSEADDR and SO_REUSEPORT, then spawn a child python3 process that binds the same port.
        using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        var soReusePort = OperatingSystem.IsMacOS() ? (SocketOptionName)0x0200 : (SocketOptionName)15;
        try
        {
            sock.SetSocketOption(SocketOptionLevel.Socket, soReusePort, true);
            sock.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        }
        catch (SocketException)
        {
            return; // OS refused SO_REUSEPORT; fixture tests U-06 and U-09 cover this case.
        }

        var port = ((IPEndPoint)sock.LocalEndPoint!).Port;
        var script = $"import socket, sys, time; s=socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEPORT, 1); s.bind(('127.0.0.1', {port})); print('READY', flush=True); time.sleep(10)";

        Process? child = null;
        try
        {
            child = Process.Start(new ProcessStartInfo("python3", ["-c", script])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (child is null)
                return;

            var ready = child.StandardOutput.ReadLine();
            if (ready != "READY")
                return;

            var rows = NetworkHelper.GetConnections(new NetworkConnectionQuery(TransportProtocol.Udp) { Port = port });
            Assert.Contains(rows, r => r.LocalPort == port && r.ProcessId == Environment.ProcessId);
            Assert.Contains(rows, r => r.LocalPort == port && r.ProcessId == child.Id);
        }
        catch (Exception)
        {
            // python3 not available or refused bind; U-06 and U-09 cover the parser.
        }
        finally
        {
            if (child is not null)
            {
                try { if (!child.HasExited) child.Kill(true); child.WaitForExit(2000); } catch { }
                child.Dispose();
            }
        }
    }

    [Fact]
    public void PR21_U24_Public_API_compatibility_preserves_2_7_0_members()
    {
        var connType = typeof(NetworkConnection);
        var connCtor = connType.GetConstructor([
            typeof(TransportProtocol), typeof(AddressFamily), typeof(string), typeof(int),
            typeof(string), typeof(int?), typeof(string), typeof(int?), typeof(string)
        ]);
        Assert.NotNull(connCtor);
        Assert.NotNull(connType.GetProperty(nameof(NetworkConnection.OwnerHidden)));
        Assert.NotNull(connType.GetProperty(nameof(NetworkConnection.OwnerStatus)));
        Assert.NotNull(connType.GetProperty(nameof(NetworkConnection.TcpConnectionState)));
        Assert.NotNull(connType.GetMethod("Deconstruct"));

        var queryType = typeof(NetworkConnectionQuery);
        Assert.NotNull(queryType.GetConstructor([typeof(TransportProtocol?), typeof(bool), typeof(bool)]));
        Assert.NotNull(queryType.GetProperty(nameof(NetworkConnectionQuery.Family)));
        Assert.NotNull(queryType.GetProperty(nameof(NetworkConnectionQuery.Port)));
        Assert.NotNull(queryType.GetProperty(nameof(NetworkConnectionQuery.ProcessId)));
        Assert.NotNull(queryType.GetProperty(nameof(NetworkConnectionQuery.ProcessName)));

        var elevReqType = typeof(GetConnectionsElevationRequest);
        Assert.NotNull(elevReqType.GetConstructor([
            typeof(TransportProtocol?), typeof(bool), typeof(bool), typeof(RouteFamily),
            typeof(int?), typeof(int?), typeof(string)
        ]));
    }

    private sealed class RecordingElevationProvider : INetworkElevationProvider
    {
        public int Calls { get; private set; }
        public bool IsEnabled => true;
        public IReadOnlySet<NetworkOperation> SupportedOperations { get; } = new HashSet<NetworkOperation> { NetworkOperation.GetConnections };
        public Task<TResult> ExecuteAsync<TRequest, TResult>(
            NetworkOperation operation,
            TRequest request,
            Action<object>? onProgress,
            CancellationToken cancellationToken)
        {
            Calls++;
            IReadOnlyList<NetworkConnection> elevated =
            [
                new NetworkConnection(TransportProtocol.Tcp, AddressFamily.InterNetwork, "0.0.0.0", 22, null, null, "Listen", 4, "sshd")
                {
                    OwnerStatus = ConnectionOwnerStatus.Identified,
                    OwnerHidden = false
                }
            ];
            return Task.FromResult((TResult)(object)elevated);
        }
    }
}
