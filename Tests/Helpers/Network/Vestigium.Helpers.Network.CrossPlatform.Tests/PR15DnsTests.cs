using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR15DnsTests
{
    [Fact]
    public async Task PR15_U14_Dns_lookup_honors_pinned_source_address()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        IPAddress? seenSource = null;

        var serveTask = Task.Run(async () =>
        {
            var req = await server.ReceiveAsync();
            seenSource = req.RemoteEndPoint.Address;
            var resp = BuildSimpleAResponse(req.Buffer, "192.0.2.10");
            await server.SendAsync(resp, req.RemoteEndPoint);
        });

        var res = await NetworkHelper.LookupAsync("example.test", new DnsLookupOptions
        {
            Server = "127.0.0.1",
            Port = port,
            SourceAddress = "127.0.0.1",
            Timeout = TimeSpan.FromSeconds(2)
        });

        await serveTask;
        Assert.Equal(DnsRcode.NoError, res.Rcode);
        Assert.Equal(IPAddress.Loopback, seenSource);
    }

    [Fact]
    public void PR15_U15_Resolver_file_fixtures_parse_and_prioritize_upstream()
    {
        var upstream = DnsClient.ParseResolvConf("# upstream\nnameserver 1.1.1.1\nnameserver 8.8.8.8\n");
        var etc = DnsClient.ParseResolvConf("nameserver 127.0.0.53\n");
        var merged = DnsClient.MergeOsDnsServers(upstream, [], etc);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], merged);

        var loopbackOnly = DnsClient.MergeOsDnsServers([], [], etc);
        Assert.Equal(["127.0.0.53"], loopbackOnly);
    }

    [Fact]
    public async Task PR15_U16_Dns_TCP_stall_returns_Timeout_and_close_returns_Failed()
    {
        // Stalling TCP server
        using var stallListener = new TcpListener(IPAddress.Loopback, 0);
        stallListener.Start();
        var stallPort = ((IPEndPoint)stallListener.LocalEndpoint).Port;
        using var udpForStall = new UdpClient(new IPEndPoint(IPAddress.Loopback, stallPort));
        var stallUdpTask = Task.Run(async () =>
        {
            var req = await udpForStall.ReceiveAsync();
            var trunc = BuildTruncatedResponse(req.Buffer);
            await udpForStall.SendAsync(trunc, req.RemoteEndPoint);
        });
        var stallTcpTask = Task.Run(async () =>
        {
            using var client = await stallListener.AcceptTcpClientAsync();
            await Task.Delay(2000);
        });

        var stallRes = await NetworkHelper.LookupAsync("stall.test", new DnsLookupOptions
        {
            Server = "127.0.0.1",
            Port = stallPort,
            Timeout = TimeSpan.FromMilliseconds(200)
        });
        Assert.Equal(DnsRcode.Timeout, stallRes.Rcode);

        // Closing TCP server
        using var closeListener = new TcpListener(IPAddress.Loopback, 0);
        closeListener.Start();
        var closePort = ((IPEndPoint)closeListener.LocalEndpoint).Port;
        using var udpForClose = new UdpClient(new IPEndPoint(IPAddress.Loopback, closePort));
        var closeUdpTask = Task.Run(async () =>
        {
            var req = await udpForClose.ReceiveAsync();
            var trunc = BuildTruncatedResponse(req.Buffer);
            await udpForClose.SendAsync(trunc, req.RemoteEndPoint);
        });
        var closeTcpTask = Task.Run(async () =>
        {
            using var client = await closeListener.AcceptTcpClientAsync();
            client.Close();
        });

        var closeRes = await NetworkHelper.LookupAsync("close.test", new DnsLookupOptions
        {
            Server = "127.0.0.1",
            Port = closePort,
            Timeout = TimeSpan.FromSeconds(2)
        });
        Assert.Equal(DnsRcode.Failed, closeRes.Rcode);
        await Task.WhenAll(stallUdpTask, closeUdpTask, closeTcpTask);
    }

    [Fact]
    public async Task PR15_U17_Soa_fixture_decodes_all_fields_and_parallel_lookups_preserve_order()
    {
        var soaMsg = BuildSoaResponse(0x4242, "example.test", "ns1.example.test", "hostmaster.example.test", 2026123001, 7200, 900, 1209600, 300);
        var parsed = DnsClient.Parse("example.test", DnsRecordType.Soa, "127.0.0.1", soaMsg, false, TimeSpan.FromMilliseconds(1), 0x4242);
        Assert.Single(parsed.Answers);
        Assert.Equal("ns1.example.test hostmaster.example.test 2026123001 7200 900 1209600 300", parsed.Answers[0].Data);

        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        var serveTask = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                var req = await server.ReceiveAsync();
                var resp = BuildSimpleAResponse(req.Buffer, $"192.0.2.{i + 1}");
                await server.SendAsync(resp, req.RemoteEndPoint);
            }
        });

        var results = await NetworkHelper.LookupManyAsync(
            ["a.test", "b.test", "c.test"],
            new DnsLookupOptions { Server = "127.0.0.1", Port = port, MaxConcurrency = 3, Timeout = TimeSpan.FromSeconds(2) });
        await serveTask;
        Assert.Equal(["a.test", "b.test", "c.test"], results.Select(r => r.Question).ToArray());
    }

    [Fact]
    public void PR15_U18_ProbeDns_maps_every_response_code()
    {
        Assert.Equal(DnsProbeStatus.Answered, DnsProbeEngine.Map(DnsRcode.NoError));
        Assert.Equal(DnsProbeStatus.Answered, DnsProbeEngine.Map(DnsRcode.NxDomain));
        Assert.Equal(DnsProbeStatus.Refused, DnsProbeEngine.Map(DnsRcode.Refused));
        Assert.Equal(DnsProbeStatus.TimedOut, DnsProbeEngine.Map(DnsRcode.Timeout));
        Assert.Equal(DnsProbeStatus.ServFail, DnsProbeEngine.Map(DnsRcode.ServFail));
        Assert.Equal(DnsProbeStatus.Failed, DnsProbeEngine.Map(DnsRcode.FormErr));
        Assert.Equal(DnsProbeStatus.Failed, DnsProbeEngine.Map(DnsRcode.NotImp));
        Assert.Equal(DnsProbeStatus.Failed, DnsProbeEngine.Map(DnsRcode.Failed));
    }

    private static byte[] BuildSimpleAResponse(byte[] query, string ipv4)
    {
        using var ms = new MemoryStream();
        ms.Write(query, 0, query.Length);
        var buf = ms.ToArray();
        buf[2] = 0x81; buf[3] = 0x80; // QR=1, RD=1, RA=1, NoError
        buf[6] = 0x00; buf[7] = 0x01; // ANCOUNT=1
        ms.SetLength(0);
        ms.Write(buf);
        // Pointer to question name at offset 12 (0xC00C)
        ms.Write([0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04]);
        ms.Write(IPAddress.Parse(ipv4).GetAddressBytes());
        return ms.ToArray();
    }

    private static byte[] BuildTruncatedResponse(byte[] query)
    {
        var buf = (byte[])query.Clone();
        buf[2] = 0x83; // QR=1, TC=1, RD=1
        buf[3] = 0x80;
        return buf;
    }

    private static byte[] BuildSoaResponse(ushort id, string qname, string mname, string rname, uint serial, uint refresh, uint retry, uint expire, uint minimum)
    {
        var query = DnsClient.EncodeQuery(id, qname, DnsRecordType.Soa, true);
        using var rdata = new MemoryStream();
        WriteLabels(rdata, mname);
        WriteLabels(rdata, rname);
        Span<byte> nums = stackalloc byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(nums[0..], serial);
        BinaryPrimitives.WriteUInt32BigEndian(nums[4..], refresh);
        BinaryPrimitives.WriteUInt32BigEndian(nums[8..], retry);
        BinaryPrimitives.WriteUInt32BigEndian(nums[12..], expire);
        BinaryPrimitives.WriteUInt32BigEndian(nums[16..], minimum);
        rdata.Write(nums);
        var rdBytes = rdata.ToArray();

        using var ms = new MemoryStream();
        query[2] = 0x81; query[3] = 0x80;
        query[6] = 0x00; query[7] = 0x01;
        ms.Write(query);
        ms.Write([0xC0, 0x0C, 0x00, 0x06, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C]);
        Span<byte> rdLen = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(rdLen, (ushort)rdBytes.Length);
        ms.Write(rdLen);
        ms.Write(rdBytes);
        return ms.ToArray();
    }

    private static void WriteLabels(MemoryStream ms, string name)
    {
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var b = System.Text.Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.WriteByte(0);
    }
}
