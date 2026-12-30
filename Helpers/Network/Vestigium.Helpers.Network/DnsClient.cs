using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class DnsClient
{
    private const string SystemdUpstreamResolvConf = "/run/systemd/resolve/resolv.conf";
    private const string EtcResolvConf = "/etc/resolv.conf";

    public static async Task<DnsLookupResult> LookupAsync(string name, DnsLookupOptions? options, CancellationToken token)
    {
        var qname = HelperGuard.NotBlank(name, nameof(name)).Trim();
        var o = options ?? new DnsLookupOptions();
        if (o.Port is < 1 or > 65535)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Dns, nameof(LookupAsync), $"Port={o.Port}");
            throw new ArgumentOutOfRangeException(nameof(o.Port), "Port must be 1–65535.");
        }

        if (o.Timeout < TimeSpan.FromMilliseconds(10) || o.Timeout > TimeSpan.FromSeconds(60))
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Dns, nameof(LookupAsync), $"Timeout={o.Timeout}");
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        }

        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        DnsWireName.Guard(qname);
        var question = PrepareQuestion(qname, o.Type);
        if (o.Type != DnsRecordType.Ptr)
            DnsWireName.Guard(question);

        NetworkLog.Pending(
            HelperLog.Subcategories.Dns,
            $"lookup q={question} type={o.Type} server={o.Server ?? "os"}");

        var started = Stopwatch.StartNew();
        DnsLookupResult result;
        var isPinned = EgressBind.IsPinned(o.InterfaceIndex, o.SourceAddress);
        var osDns = FirstOsDnsServer(o.InterfaceIndex, o.SourceAddress);
        if (!isPinned && string.IsNullOrWhiteSpace(o.Server) && osDns is null && o.Type is DnsRecordType.A or DnsRecordType.Aaaa or DnsRecordType.Any)
            result = await OsLookupAsync(question, o, started, token).ConfigureAwait(false);
        else
            result = await WireLookupAsync(question, o, started, token).ConfigureAwait(false);

        NetworkLog.Success(
            HelperLog.Subcategories.Dns,
            $"{result.Rcode} q={result.Question} type={result.Type} server={result.Server ?? "os"} answers={result.Answers.Count} tcp={result.UsedTcp}");
        return result;
    }

    public static async Task<IReadOnlyList<DnsLookupResult>> LookupManyAsync(
        IEnumerable<string>? names,
        DnsLookupOptions? options,
        CancellationToken token)
    {
        var list = names?.ToArray() ?? [];
        HelperGuard.NotEmpty(list, nameof(names));
        var o = options ?? new DnsLookupOptions();
        if (o.MaxConcurrency is < DnsLookupOptions.MinConcurrency or > DnsLookupOptions.MaxAllowedConcurrency)
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"MaxConcurrency must be between {DnsLookupOptions.MinConcurrency} and {DnsLookupOptions.MaxAllowedConcurrency}.");

        var results = new DnsLookupResult[list.Length];
        if (o.MaxConcurrency == 1 || list.Length == 1)
        {
            for (var i = 0; i < list.Length; i++)
                results[i] = await LookupAsync(list[i], o, token).ConfigureAwait(false);
            return results;
        }

        using var gate = new SemaphoreSlim(o.MaxConcurrency, o.MaxConcurrency);
        var tasks = new Task[list.Length];
        for (var i = 0; i < list.Length; i++)
        {
            var index = i;
            var target = list[index];
            tasks[index] = Task.Run(async () =>
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    results[index] = await LookupAsync(target, o, token).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            }, token);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    internal static IReadOnlyList<string> OsDnsServers()
    {
        var adapterServers = new List<string>();
        try
        {
            adapterServers.AddRange(
                NetworkInventoryEngine.Capture()
                    .Adapters
                    .SelectMany(a => a.DnsServers));
        }
        catch (NetworkInformationException)
        {
        }

        var upstreamServers = new List<string>();
        var etcServers = new List<string>();
        if (OperatingSystem.IsLinux())
        {
            upstreamServers.AddRange(ReadResolvConfFile(SystemdUpstreamResolvConf));
            etcServers.AddRange(ReadResolvConfFile(EtcResolvConf));
        }
        else if (OperatingSystem.IsMacOS())
        {
            etcServers.AddRange(ReadResolvConfFile(EtcResolvConf));
        }

        return MergeOsDnsServers(upstreamServers, adapterServers, etcServers);
    }

    internal static IReadOnlyList<string> MergeOsDnsServers(
        IEnumerable<string> systemdUpstream,
        IEnumerable<string> adapterServers,
        IEnumerable<string> etcResolvConf)
    {
        var ordered = new List<IPAddress>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<string> source)
        {
            foreach (var raw in source)
            {
                if (!IPAddress.TryParse(raw?.Trim(), out var ip))
                    continue;
                var text = ip.ToString();
                if (seen.Add(text))
                    ordered.Add(ip);
            }
        }

        // On Linux with systemd-resolved, upstream servers in /run/systemd/resolve/resolv.conf come first (R-17).
        AddRange(systemdUpstream);
        AddRange(adapterServers);
        AddRange(etcResolvConf);

        var nonLoopback = ordered.Where(ip => !IPAddress.IsLoopback(ip)).ToList();
        var chosen = nonLoopback.Count > 0 ? nonLoopback : ordered;
        return chosen
            .OrderBy(ip => ip.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(ip => ip.ToString())
            .ToArray();
    }

    internal static IReadOnlyList<string> ReadResolvConfFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return [];
            return ParseResolvConf(File.ReadAllText(path));
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseResolvConf(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        var servers = new List<string>();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                continue;
            var comment = trimmed.IndexOfAny(['#', ';']);
            if (comment >= 0)
                trimmed = trimmed[..comment].Trim();
            if (!trimmed.StartsWith("nameserver", StringComparison.OrdinalIgnoreCase))
                continue;
            var parts = trimmed.Split([' ', '	'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;
            var candidate = parts[1];
            var pct = candidate.IndexOf('%');
            if (pct >= 0)
                candidate = candidate[..pct];
            if (IPAddress.TryParse(candidate, out var ip))
                servers.Add(ip.ToString());
        }

        return servers;
    }

    private static string? FirstOsDnsServer(int interfaceIndex, string? sourceAddress)
    {
        AddressFamily? requiredFamily = null;
        if (!string.IsNullOrWhiteSpace(sourceAddress) && IPAddress.TryParse(sourceAddress.Trim(), out var srcIp))
            requiredFamily = srcIp.AddressFamily;

        if (interfaceIndex >= 1)
        {
            var nic = EgressBind.FindAdapter(interfaceIndex);
            if (nic is not null)
            {
                var nicDns = nic.GetIPProperties().DnsAddresses
                    .Where(ip => requiredFamily is null || ip.AddressFamily == requiredFamily.Value)
                    .OrderBy(ip => IPAddress.IsLoopback(ip) ? 1 : 0)
                    .ThenBy(ip => ip.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                    .FirstOrDefault();
                if (nicDns is not null)
                    return nicDns.ToString();
            }
        }

        var all = OsDnsServers();
        if (requiredFamily is { } fam)
        {
            var match = all.FirstOrDefault(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == fam);
            if (match is not null)
                return match;
        }

        return all.FirstOrDefault();
    }

    private static string PrepareQuestion(string name, DnsRecordType type)
    {
        if (type != DnsRecordType.Ptr)
            return name.Trim().TrimEnd('.');

        if (IPAddress.TryParse(name, out var ip))
            return ip.AddressFamily == AddressFamily.InterNetworkV6
                ? ToIp6Arpa(ip)
                : string.Join('.', ip.GetAddressBytes().Reverse()) + ".in-addr.arpa";
        return name.Trim().TrimEnd('.');
    }

    private static string ToIp6Arpa(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        var parts = new List<string>(32);
        foreach (var b in bytes)
        {
            parts.Add((b & 0xF).ToString("x"));
            parts.Add((b >> 4).ToString("x"));
        }
        parts.Reverse();
        return string.Join('.', parts) + ".ip6.arpa";
    }

    private static async Task<DnsLookupResult> OsLookupAsync(
        string question,
        DnsLookupOptions options,
        Stopwatch started,
        CancellationToken token)
    {
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
        timed.CancelAfter(options.Timeout);
        try
        {
            var family = options.Type == DnsRecordType.Aaaa ? AddressFamily.InterNetworkV6
                : options.Type == DnsRecordType.A ? AddressFamily.InterNetwork
                : AddressFamily.Unspecified;
            var task = family == AddressFamily.Unspecified
                ? Dns.GetHostAddressesAsync(question, timed.Token)
                : Dns.GetHostAddressesAsync(question, family, timed.Token);
            var addresses = await task.WaitAsync(options.Timeout, token).ConfigureAwait(false);
            var answers = addresses
                .Where(a => options.Type != DnsRecordType.A || a.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => options.Type != DnsRecordType.Aaaa || a.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => new DnsRecord(
                    a.AddressFamily == AddressFamily.InterNetworkV6 ? DnsRecordType.Aaaa : DnsRecordType.A,
                    question,
                    0,
                    a.ToString()))
                .ToArray();
            var rcode = answers.Length == 0 ? DnsRcode.NxDomain : DnsRcode.NoError;
            return new DnsLookupResult(question, options.Type, null, rcode, false, false, started.Elapsed, answers);
        }
        catch (TimeoutException)
        {
            return new DnsLookupResult(question, options.Type, null, DnsRcode.Timeout, false, false, started.Elapsed, []);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new DnsLookupResult(question, options.Type, null, DnsRcode.Timeout, false, false, started.Elapsed, []);
        }
        catch (SocketException)
        {
            return new DnsLookupResult(question, options.Type, null, DnsRcode.NxDomain, false, false, started.Elapsed, []);
        }
    }

    private static async Task<DnsLookupResult> WireLookupAsync(
        string question,
        DnsLookupOptions options,
        Stopwatch started,
        CancellationToken token)
    {
        var server = options.Server;
        if (string.IsNullOrWhiteSpace(server))
            server = FirstOsDnsServer(options.InterfaceIndex, options.SourceAddress) ?? "127.0.0.1";

        if (!IPAddress.TryParse(server, out var serverIp))
        {
            try
            {
                var resolved = await Dns.GetHostAddressesAsync(server, token).ConfigureAwait(false);
                AddressFamily? srcFam = !string.IsNullOrWhiteSpace(options.SourceAddress) && IPAddress.TryParse(options.SourceAddress.Trim(), out var sip)
                    ? sip.AddressFamily
                    : null;
                serverIp = (srcFam is { } f ? resolved.FirstOrDefault(a => a.AddressFamily == f) : null)
                    ?? resolved.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? resolved.FirstOrDefault();
            }
            catch (SocketException)
            {
                serverIp = null;
            }
        }

        if (serverIp is null)
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Failed, false, false, started.Elapsed, []);

        // R-16: SourceAddress family mismatch with server is ArgumentException.
        if (!string.IsNullOrWhiteSpace(options.SourceAddress)
            && IPAddress.TryParse(options.SourceAddress.Trim(), out var sourceIp)
            && sourceIp.AddressFamily != serverIp.AddressFamily)
        {
            throw new ArgumentException(
                $"SourceAddress family ({sourceIp.AddressFamily}) does not match DNS server family ({serverIp.AddressFamily}).",
                nameof(options));
        }

        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        var query = EncodeQuery(id, question, options.Type, options.RecursionDesired);
        try
        {
            var (udp, truncated) = await UdpExchangeAsync(serverIp, options.Port, query, options.Timeout, options.InterfaceIndex, options.SourceAddress, token).ConfigureAwait(false);
            var usedTcp = false;
            var message = udp;
            if (!truncated && (udp.Length < 4 || (udp[2] & 0x02) == 0))
                return Parse(question, options.Type, server, message, usedTcp, started.Elapsed, expectedId: id);
            message = await TcpExchangeAsync(serverIp, options.Port, query, options.Timeout, options.InterfaceIndex, options.SourceAddress, token).ConfigureAwait(false);
            usedTcp = true;

            return Parse(question, options.Type, server, message, usedTcp, started.Elapsed, expectedId: id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Timeout, false, false, started.Elapsed, []);
        }
        catch (TimeoutException)
        {
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Timeout, false, false, started.Elapsed, []);
        }
        catch (EndOfStreamException)
        {
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Failed, false, true, started.Elapsed, []);
        }
        catch (IOException)
        {
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Failed, false, true, started.Elapsed, []);
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.TimedOut or SocketError.ConnectionReset)
        {
            var code = ex.SocketErrorCode == SocketError.ConnectionRefused ? DnsRcode.Refused : DnsRcode.Timeout;
            return new DnsLookupResult(question, options.Type, server, code, false, false, started.Elapsed, []);
        }
        catch (SocketException)
        {
            return new DnsLookupResult(question, options.Type, server, DnsRcode.Failed, false, false, started.Elapsed, []);
        }
    }

    internal static byte[] EncodeQuery(ushort id, string qname, DnsRecordType type, bool rd)
    {
        DnsWireName.Guard(qname);
        using var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)(rd ? 0x0100 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1);
        ms.Write(header);
        WriteName(ms, qname);
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail, (ushort)type);
        BinaryPrimitives.WriteUInt16BigEndian(tail[2..], 1);
        ms.Write(tail);
        return ms.ToArray();
    }

    private static void WriteName(MemoryStream ms, string name)
    {
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
    }

    internal static bool IsExpectedDnsPeer(EndPoint? remote, IPAddress server, int port)
    {
        if (remote is not IPEndPoint ip || ip.Port != port)
            return false;
        return AddressesEqual(ip.Address, server);
    }

    private static bool AddressesEqual(IPAddress left, IPAddress right)
    {
        while (true)
        {
            if (left.Equals(right))
                return true;
            if (left.IsIPv4MappedToIPv6)
            {
                left = left.MapToIPv4();
                continue;
            }
            if (right.IsIPv4MappedToIPv6)
            {
                right = right.MapToIPv4();
                continue;
            }
            return false;
        }
    }

    private static async Task<(byte[] Data, bool Truncated)> UdpExchangeAsync(
        IPAddress server,
        int port,
        byte[] query,
        TimeSpan timeout,
        int interfaceIndex,
        string? sourceAddress,
        CancellationToken token)
    {
        using var udp = new UdpClient(server.AddressFamily);
        EgressBind.Apply(udp.Client, interfaceIndex, sourceAddress);
        udp.Client.ReceiveTimeout = (int)timeout.TotalMilliseconds;
        var expected = new IPEndPoint(server, port);
        await udp.SendAsync(query, expected, token).ConfigureAwait(false);

        var clock = Stopwatch.StartNew();
        while (true)
        {
            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException();

            var receive = udp.ReceiveAsync(token).AsTask();
            var winner = await Task.WhenAny(receive, Task.Delay(remaining, token)).ConfigureAwait(false);
            if (winner != receive)
                throw new TimeoutException();

            var result = await receive.ConfigureAwait(false);
            if (!IsExpectedDnsPeer(result.RemoteEndPoint, server, port))
            {
                NetworkLog.DnsPeerMismatch($"udp discarded foreign source={result.RemoteEndPoint}", fatal: false);
                continue;
            }

            return (result.Buffer, result.Buffer.Length >= 4 && (result.Buffer[2] & 0x02) != 0);
        }
    }

    internal static async Task<byte[]> TcpExchangeAsync(
        IPAddress server,
        int port,
        byte[] query,
        TimeSpan timeout,
        int interfaceIndex,
        string? sourceAddress,
        CancellationToken token)
    {
        using var tcp = new TcpClient(server.AddressFamily);
        EgressBind.Apply(tcp.Client, interfaceIndex, sourceAddress);
        using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
        timed.CancelAfter(timeout);
        try
        {
            await tcp.ConnectAsync(server, port, timed.Token).ConfigureAwait(false);
            if (!IsExpectedDnsPeer(tcp.Client.RemoteEndPoint, server, port))
            {
                NetworkLog.DnsPeerMismatch("tcp peer mismatch", fatal: true);
                throw new SocketException((int)SocketError.HostUnreachable);
            }

            var stream = tcp.GetStream();
            var prefix = new byte[2 + query.Length];
            BinaryPrimitives.WriteUInt16BigEndian(prefix, (ushort)query.Length);
            Buffer.BlockCopy(query, 0, prefix, 2, query.Length);
            await stream.WriteAsync(prefix, timed.Token).ConfigureAwait(false);
            var lenBuf = new byte[2];
            await ReadExactAsync(stream, lenBuf, timed.Token).ConfigureAwait(false);
            var len = BinaryPrimitives.ReadUInt16BigEndian(lenBuf);
            var body = new byte[len];
            await ReadExactAsync(stream, body, timed.Token).ConfigureAwait(false);
            return body;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("DNS TCP exchange timed out.");
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), token).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException();
            read += n;
        }
    }

    internal static DnsLookupResult Parse(
        string question,
        DnsRecordType type,
        string? server,
        byte[] message,
        bool usedTcp,
        TimeSpan elapsed,
        ushort expectedId)
    {
        if (message.Length < 12)
            return new DnsLookupResult(question, type, server, DnsRcode.FormErr, false, usedTcp, elapsed, []);

        var id = BinaryPrimitives.ReadUInt16BigEndian(message);
        if (id != expectedId)
            return new DnsLookupResult(question, type, server, DnsRcode.FormErr, false, usedTcp, elapsed, []);

        var flags = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2));
        var truncated = (flags & 0x0200) != 0;
        var rcode = (DnsRcode)(flags & 0x000F);
        var qd = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(4));
        var an = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var offset = 12;
        for (var i = 0; i < qd && offset < message.Length; i++)
            SkipName(message, ref offset, 0);
        if (offset + 4 <= message.Length && qd > 0)
            offset += 4;

        var answers = new List<DnsRecord>(an);
        for (var i = 0; i < an && offset < message.Length; i++)
        {
            if (!TryReadRecord(message, ref offset, out var record))
                break;
            answers.Add(record);
        }

        return new DnsLookupResult(question, type, server, rcode, truncated, usedTcp, elapsed, answers);
    }

    private static bool TryReadRecord(byte[] message, ref int offset, out DnsRecord record)
    {
        record = new DnsRecord(DnsRecordType.A, "", 0, "");
        var name = ReadName(message, ref offset, 0);
        if (offset + 10 > message.Length)
            return false;
        var type = (DnsRecordType)BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset));
        offset += 2;
        offset += 2;
        var ttl = BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(offset));
        offset += 4;
        var rdlen = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset));
        offset += 2;
        if (offset + rdlen > message.Length)
            return false;
        var data = DecodeRdata(type, message, offset, rdlen);
        offset += rdlen;
        record = new DnsRecord(type, name, ttl, data);
        return true;
    }

    private static string DecodeRdata(DnsRecordType type, byte[] message, int offset, int length)
    {
        try
        {
            return type switch
            {
                DnsRecordType.A when length == 4 => new IPAddress(message.AsSpan(offset, 4)).ToString(),
                DnsRecordType.Aaaa when length == 16 => new IPAddress(message.AsSpan(offset, 16)).ToString(),
                DnsRecordType.Ns or DnsRecordType.Cname or DnsRecordType.Ptr => ReadNameAt(message, offset),
                DnsRecordType.Mx when length >= 2 =>
                    BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset)) + " " + ReadNameAt(message, offset + 2),
                DnsRecordType.Txt => DecodeTxt(message, offset, length),
                DnsRecordType.Soa => DecodeSoa(message, offset, length),
                DnsRecordType.Srv when length >= 6 =>
                    $"{BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset))} {BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset + 2))} {BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset + 4))} {ReadNameAt(message, offset + 6)}",
                _ => Convert.ToHexString(message.AsSpan(offset, length))
            };
        }
        catch (Exception)
        {
            return Convert.ToHexString(message.AsSpan(offset, Math.Min(length, message.Length - offset)));
        }
    }

    private static string DecodeSoa(byte[] message, int offset, int length)
    {
        var end = offset + length;
        var pos = offset;
        var mname = ReadName(message, ref pos, 0);
        if (pos >= end)
            return mname;
        var rname = ReadName(message, ref pos, 0);
        if (pos + 20 > end)
            return $"{mname} {rname}".Trim();
        var serial = BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(pos, 4));
        var refresh = BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(pos + 4, 4));
        var retry = BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(pos + 8, 4));
        var expire = BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(pos + 12, 4));
        var minimum = BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(pos + 16, 4));
        return $"{mname} {rname} {serial} {refresh} {retry} {expire} {minimum}";
    }

    private static string DecodeTxt(byte[] message, int offset, int length)
    {
        var end = offset + length;
        var parts = new List<string>();
        var i = offset;
        while (i < end)
        {
            var len = message[i++];
            if (i + len > end)
                break;
            parts.Add(Encoding.UTF8.GetString(message, i, len));
            i += len;
        }
        return string.Join("", parts);
    }

    private static string ReadNameAt(byte[] message, int offset)
    {
        var pos = offset;
        return ReadName(message, ref pos, 0);
    }

    private static string ReadName(byte[] message, ref int offset, int depth)
    {
        if (depth > 10 || offset >= message.Length)
            return string.Empty;
        var labels = new List<string>();
        while (offset < message.Length)
        {
            var len = message[offset];
            if (len == 0)
            {
                offset++;
                break;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 1 >= message.Length)
                    break;
                var ptr = ((len & 0x3F) << 8) | message[offset + 1];
                offset += 2;
                var jumped = ptr;
                labels.Add(ReadName(message, ref jumped, depth + 1));
                break;
            }

            offset++;
            if (offset + len > message.Length)
                break;
            labels.Add(Encoding.ASCII.GetString(message, offset, len));
            offset += len;
        }

        return string.Join('.', labels.Where(l => l.Length > 0));
    }

    private static void SkipName(byte[] message, ref int offset, int depth)
    {
        ReadName(message, ref offset, depth);
    }
}
