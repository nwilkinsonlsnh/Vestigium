using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class IcmpTraceEngine
{
    private const int UdpBasePort = 33434;

    public static NetworkJob<IcmpTraceResult> Create(string target, IcmpTraceOptions? options)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var o = (options ?? new IcmpTraceOptions()).Clone();
        Guard(o);
        TraceResolve.Guard(o.Family);
        TraceResolve.GuardLiteral(host, o.Family);
        var jobId = "trace-" + HelperLog.NewId();
        return new NetworkJob<IcmpTraceResult>(jobId, "icmpTrace", (token, progress) => RunAsync(jobId, host, o, token, progress));
    }

    public static async IAsyncEnumerable<IcmpTraceHop> StreamAsync(
        string target,
        IcmpTraceOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<IcmpTraceHop>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        var copy = (options ?? new IcmpTraceOptions()).Clone();
        var userCallback = copy.OnHop;
        copy.OnHop = hop =>
        {
            userCallback?.Invoke(hop);
            channel.Writer.TryWrite(hop);
        };

        var job = Create(target, copy);
        var runTask = Task.Run(async () =>
        {
            try
            {
                await job.RunAsync(cancellationToken).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        await foreach (var hop in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            yield return hop;

        await runTask.ConfigureAwait(false);
    }

    private static void Guard(IcmpTraceOptions o)
    {
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        if (o.MaxHops is < 1 or > 255)
            throw new ArgumentOutOfRangeException(nameof(o.MaxHops), "MaxHops must be between 1 and 255.");
        if (o.ProbesPerHop is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(o.ProbesPerHop), "ProbesPerHop must be between 1 and 30.");
        if (o.ParallelHops is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(o.ParallelHops), "ParallelHops must be between 1 and 30.");
        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        if (o.BufferSize is < IcmpEchoOptions.MinBufferSize or > IcmpEchoOptions.MaxBufferSize)
            throw new ArgumentOutOfRangeException(nameof(o.BufferSize), "BufferSize must be between 1 and 65500.");
        if (o.TcpPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(o.TcpPort), "TcpPort must be between 1 and 65535.");
    }

    internal static async Task<IcmpTraceResult> RunAsync(
        string jobId,
        string target,
        IcmpTraceOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        NetworkLog.Pending(HelperLog.Subcategories.Icmp, $"trace job={jobId} target={target} maxHops={options.MaxHops}");
        IPAddress resolved;
        try
        {
            resolved = await IcmpTransportFactory.ResolveTargetAsync(target, options.Family, options.SourceAddress, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new IcmpTraceResult(jobId, target, null, NetworkJobStatus.Failed, false, options.Protocol ?? ProbeProtocol.Icmp, 0, []);
        }

        var resolvedText = resolved.ToString();
        var buffer = new byte[options.BufferSize];
        Array.Fill(buffer, (byte)'v');
        var timeoutMs = (int)options.Timeout.TotalMilliseconds;

        var protocol = options.Protocol ?? (options.PreferUdp ? ProbeProtocol.Udp : ProbeProtocol.Icmp);
        var needsElevation = false;
        var elevationSuggested = false;

        // Default trace on Linux falls back to UDP when ICMP is refused without elevation (R-80),
        // or routes to the elevation provider when enabled (R-78).
        if (options.Protocol is null && !options.PreferUdp && OperatingSystem.IsLinux())
        {
            var probeCheck = await IcmpTransportFactory.Current.SendAsync(
                new IcmpProbeRequest(resolved, buffer, Math.Min(timeoutMs, 1000), 1, false, options.InterfaceIndex, options.SourceAddress, 1),
                token).ConfigureAwait(false);
            if (probeCheck.Status == IcmpEchoStatus.ProtocolForbidden && options.PathpingHandoff is { } handoff)
            {
                // A path ping forwards as one Pathping operation, so the trace must not forward itself.
                var pathpingRoute = NetworkElevation.Route(NetworkOperation.Pathping, supportedInProcess: true);
                if (pathpingRoute == ElevationRoute.UseProvider)
                {
                    handoff.Required = true;
                    return new IcmpTraceResult(jobId, target, resolvedText, NetworkJobStatus.Success, false, ProbeProtocol.Icmp, 0, [])
                    {
                        NeedsElevation = true
                    };
                }

                handoff.Required = false;
                protocol = ProbeProtocol.Udp;
                elevationSuggested = true;
            }
            else if (probeCheck.Status == IcmpEchoStatus.ProtocolForbidden)
            {
                var route = NetworkElevation.Route(NetworkOperation.Trace, supportedInProcess: true);
                if (route == ElevationRoute.UseProvider)
                {
                    var elevReq = new TraceElevationRequest(
                        target, options.MaxHops, options.ProbesPerHop, options.ParallelHops,
                        timeoutMs, options.BufferSize, options.PreferUdp, ProbeProtocol.Icmp,
                        options.TcpPort, options.InterfaceIndex, options.SourceAddress,
                        options.Family, options.ResolveNames, options.AllProbes);
                    return await NetworkElevation.Current!.ExecuteAsync<TraceElevationRequest, IcmpTraceResult>(
                        NetworkOperation.Trace, elevReq, obj => { if (obj is IcmpTraceHop h) options.OnHop?.Invoke(h); }, token).ConfigureAwait(false);
                }
                protocol = ProbeProtocol.Udp;
                elevationSuggested = true;
            }
        }

        options.PathpingHandoff?.OnProtocolSettled?.Invoke(protocol, resolved);

        var hops = new List<IcmpTraceHop>();
        var pendingEmit = new Dictionary<int, IcmpTraceHop>();
        var nextEmitTtl = 1;
        var reached = false;
        var status = NetworkJobStatus.Success;
        var reachedTtl = int.MaxValue;

        try
        {
            var width = Math.Clamp(options.ParallelHops, 1, options.MaxHops);
            var next = 1;
            var inflight = new List<Task<IcmpTraceHop>>();
            using var fan = CancellationTokenSource.CreateLinkedTokenSource(token);

            while ((next <= options.MaxHops || inflight.Count > 0) && !fan.IsCancellationRequested)
            {
                while (!reached && inflight.Count < width && next <= options.MaxHops && !fan.IsCancellationRequested)
                {
                    var ttl = next++;
                    inflight.Add(ProbeHopAsync(resolved, buffer, timeoutMs, ttl, options, protocol, fan.Token));
                }

                if (inflight.Count == 0)
                    break;

                var done = await Task.WhenAny(inflight).ConfigureAwait(false);
                inflight.Remove(done);
                IcmpTraceHop hop;
                try
                {
                    hop = await done.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    continue;
                }

                if (hop.Probes.Any(p => p.Status == IcmpEchoStatus.ProtocolForbidden))
                    needsElevation = true;

                if (hop.Probes.Any(p => p.Status == IcmpEchoStatus.Success || string.Equals(p.Address, resolvedText, StringComparison.OrdinalIgnoreCase)))
                {
                    if (hop.Ttl < reachedTtl)
                    {
                        reached = true;
                        reachedTtl = hop.Ttl;
                        hops.RemoveAll(h => h.Ttl > reachedTtl);
                    }
                    else if (hop.Ttl > reachedTtl)
                    {
                        continue;
                    }
                }
                else if (hop.Ttl > reachedTtl)
                {
                    continue;
                }

                hops.Add(hop);
                options.PathpingHandoff?.OnHopDiscovered?.Invoke(hop, reached && hop.Ttl == reachedTtl);
                pendingEmit[hop.Ttl] = hop;

                // Release hops to OnHop in strict TTL order (R-22).
                while (pendingEmit.Remove(nextEmitTtl, out var ready))
                {
                    if (ready.Ttl <= reachedTtl)
                    {
                        options.OnHop?.Invoke(ready);
                        progress?.Report(new NetworkProgress
                        {
                            JobId = jobId,
                            Phase = "Trace",
                            Sequence = ready.Ttl,
                            Sent = ready.Ttl,
                            Received = ready.Address is not null ? 1 : 0,
                            LastStatus = ready.Probes.FirstOrDefault()?.Status.ToString(),
                            LastRoundtripMs = ready.Probes.FirstOrDefault()?.RoundtripTimeMs
                        });
                    }
                    nextEmitTtl++;
                }

                if (reached && nextEmitTtl > reachedTtl)
                    await fan.CancelAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            status = NetworkJobStatus.Cancelled;
        }

        hops.Sort((a, b) => a.Ttl.CompareTo(b.Ttl));

        // Flush any remaining ordered hops that weren't emitted yet.
        while (pendingEmit.Remove(nextEmitTtl, out var rem))
        {
            if (rem.Ttl <= reachedTtl)
                options.OnHop?.Invoke(rem);
            nextEmitTtl++;
        }

        var result = new IcmpTraceResult(
            jobId,
            target,
            resolvedText,
            status,
            reached,
            protocol,
            hops.Count,
            hops)
        {
            NeedsElevation = needsElevation,
            ElevationSuggested = elevationSuggested
        };

        IcmpEchoEngine.LogFinished(status, $"trace job={jobId} target={target} resolved={resolvedText} hops={hops.Count} reached={reached} proto={protocol}");
        return result;
    }

    private static async Task<IcmpTraceHop> ProbeHopAsync(
        IPAddress target,
        byte[] buffer,
        int timeoutMs,
        int ttl,
        IcmpTraceOptions options,
        ProbeProtocol protocol,
        CancellationToken token)
    {
        var probes = new List<IcmpTraceProbe>(options.ProbesPerHop);
        string? hopAddress = null;
        var handoff = options.PathpingHandoff;
        PathpingHopTiming? timing = null;
        if (handoff is not null)
        {
            timing = handoff.HopTimings.GetOrAdd(ttl, _ => new PathpingHopTiming());
            timing.RecordDiscoveryStart(handoff.Clock?.Elapsed ?? TimeSpan.Zero);
        }

        try
        {
            for (var p = 1; p <= options.ProbesPerHop; p++)
            {
                token.ThrowIfCancellationRequested();
                IcmpTraceProbe row = protocol switch
                {
                    ProbeProtocol.Udp => await UdpProbeCoreAsync(target, timeoutMs, ttl, p, options.InterfaceIndex, options.SourceAddress, token, discovery: true).ConfigureAwait(false),
                    ProbeProtocol.Tcp => await TcpProbeCoreAsync(target, options.TcpPort, timeoutMs, ttl, p, options.InterfaceIndex, options.SourceAddress, token, discovery: true).ConfigureAwait(false),
                    _ => await IcmpProbeCoreAsync(target, buffer, timeoutMs, ttl, p, options.InterfaceIndex, options.SourceAddress, token, options.PathpingHandoff is not null).ConfigureAwait(false)
                };

                probes.Add(row);
                if (hopAddress is null && !string.IsNullOrWhiteSpace(row.Address) && row.Status != IcmpEchoStatus.TimedOut)
                {
                    hopAddress = row.Address;
                    if (handoff is not null)
                    {
                        var reached = row.Status == IcmpEchoStatus.Success
                            || string.Equals(hopAddress, target.ToString(), StringComparison.OrdinalIgnoreCase);
                        if (options.ResolveNames)
                            StartHopLookup(handoff, timing!, hopAddress, token);
                        handoff.OnHopAddressFound?.Invoke(new IcmpTraceHop(ttl, hopAddress, probes.ToArray()), reached);
                    }
                }

                if (row.Status == IcmpEchoStatus.ProtocolForbidden)
                    break;
                if (!options.AllProbes && row.Status == IcmpEchoStatus.TimedOut && p >= 2 && hopAddress is null)
                    break;
            }
        }
        finally
        {
            timing?.RecordDiscoveryEnd(handoff?.Clock?.Elapsed ?? TimeSpan.Zero);
        }

        string? name = null;
        if (handoff is null)
        {
            if (options.ResolveNames && hopAddress is not null)
                name = await ResolveHopNameAsync(hopAddress, token).ConfigureAwait(false);
        }
        else if (timing is not null)
        {
            name = timing.CompletedName;
        }

        return new IcmpTraceHop(ttl, hopAddress, probes, name);
    }

    /// <summary>Test hook that replaces UDP and TCP trace probes. <c>discovery</c> is true for route-discovery probes and false for path ping samples.</summary>
    internal static Func<ProbeProtocol, IPAddress, int, int, int, int, bool, CancellationToken, Task<IcmpTraceProbe>>? TraceProbeHookForTests { get; set; }

    internal static IDisposable UseTraceProbeHookForTests(Func<ProbeProtocol, IPAddress, int, int, int, int, bool, CancellationToken, Task<IcmpTraceProbe>> hook)
    {
        var previous = TraceProbeHookForTests;
        TraceProbeHookForTests = hook;
        return new TraceProbeHookScope(previous);
    }

    private sealed class TraceProbeHookScope(Func<ProbeProtocol, IPAddress, int, int, int, int, bool, CancellationToken, Task<IcmpTraceProbe>>? previous) : IDisposable
    {
        public void Dispose() => TraceProbeHookForTests = previous;
    }

    internal static Func<string, CancellationToken, Task<IPHostEntry>> ReverseLookup { get; set; }
        = static (address, token) => Dns.GetHostEntryAsync(address, token);

    private static void StartHopLookup(PathpingElevationHandoff handoff, PathpingHopTiming timing, string address, CancellationToken token)
    {
        if (timing.LookupTask is not null)
            return;

        timing.RecordLookupStart(handoff.Clock?.Elapsed ?? TimeSpan.Zero);
        var lookupCts = CancellationTokenSource.CreateLinkedTokenSource(handoff.LookupCancellation);
        var lookup = Task.Run(async () =>
        {
            try
            {
                var entry = await ReverseLookup(address, lookupCts.Token).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(entry.HostName) || string.Equals(entry.HostName, address, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : entry.HostName;
            }
            catch (Exception)
            {
                return null;
            }
        }, CancellationToken.None);

        timing.LookupTask = BoundLookupAsync(handoff, timing, lookup, lookupCts);
    }

    private static async Task<string?> BoundLookupAsync(
        PathpingElevationHandoff handoff,
        PathpingHopTiming timing,
        Task<string?> lookup,
        CancellationTokenSource lookupCts)
    {
        string? name = null;
        try
        {
            name = await lookup.WaitAsync(TimeSpan.FromMilliseconds(1500), lookupCts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            name = null;
            try { lookupCts.Cancel(); } catch (ObjectDisposedException) { }
        }
        finally
        {
            timing.RecordLookupEnd(handoff.Clock?.Elapsed ?? TimeSpan.Zero, name);
            _ = lookup.ContinueWith(
                _ =>
                {
                    try { lookupCts.Dispose(); } catch (ObjectDisposedException) { }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return name;
    }

    private static async Task<string?> ResolveHopNameAsync(string address, CancellationToken token)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            var entry = await Dns.GetHostEntryAsync(address, cts.Token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(entry.HostName) || string.Equals(entry.HostName, address, StringComparison.OrdinalIgnoreCase)
                ? null
                : entry.HostName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<IcmpTraceProbe> IcmpProbeCoreAsync(
        IPAddress target,
        byte[] buffer,
        int timeoutMs,
        int ttl,
        int probe,
        int interfaceIndex,
        string? sourceAddress,
        CancellationToken token,
        bool useAsyncSampleTransport = false)
    {
        var req = new IcmpProbeRequest(target, buffer, timeoutMs, ttl, false, interfaceIndex, sourceAddress, (ttl * 100) + probe);
        var reply = useAsyncSampleTransport
            ? await IcmpTransportFactory.Current.SendSampleAsync(req, token).ConfigureAwait(false)
            : await IcmpTransportFactory.Current.SendAsync(req, token).ConfigureAwait(false);
        var addr = reply.Status == IcmpEchoStatus.TimedOut ? null : reply.Address;
        return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Icmp, reply.Status, addr, reply.RoundtripTimeMs, reply.Detail)
        {
            RoundtripMs = reply.RoundtripMs
        };
    }

    internal static async Task<IcmpTraceProbe> UdpProbeCoreAsync(
        IPAddress target,
        int timeoutMs,
        int ttl,
        int probe,
        int interfaceIndex,
        string? sourceAddress,
        CancellationToken token,
        bool discovery = false)
    {
        if (TraceProbeHookForTests is { } udpHook)
            return await udpHook(ProbeProtocol.Udp, target, 0, timeoutMs, ttl, probe, discovery, token).ConfigureAwait(false);

        var family = target.AddressFamily;
        var port = UdpBasePort + ((ttl - 1) * 3) + (probe - 1);
        var started = Stopwatch.StartNew();

        try
        {
            using var udp = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
            EgressBind.Apply(udp, interfaceIndex, sourceAddress);
            udp.Ttl = (short)Math.Clamp(ttl, 1, 255);

            if (OperatingSystem.IsLinux())
                LinuxIcmpTransport.EnableErrorQueue(udp, family);

            Socket? macIcmp = null;
            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    macIcmp = new Socket(family, SocketType.Dgram, family == AddressFamily.InterNetworkV6 ? ProtocolType.IcmpV6 : ProtocolType.Icmp);
                    macIcmp.Bind(new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0));
                    macIcmp.ReceiveTimeout = timeoutMs;
                }
                catch (SocketException)
                {
                    macIcmp?.Dispose();
                    macIcmp = null;
                }
            }

            try
            {
                var payload = new byte[32];
                await udp.SendToAsync(payload, SocketFlags.None, new IPEndPoint(target, port), token).ConfigureAwait(false);

                var deadline = started.ElapsedMilliseconds + timeoutMs;

                if (OperatingSystem.IsLinux())
                {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        var remaining = (int)(deadline - started.ElapsedMilliseconds);
                        if (remaining <= 0)
                            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.TimedOut, null, started.ElapsedMilliseconds, "TimedOut") { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };

                        if (LinuxIcmpTransport.TryReadErrorQueue(udp, family, started.Elapsed, out var errReply))
                        {
                            var st = errReply.Status == IcmpEchoStatus.DestinationUnreachable && string.Equals(errReply.Address, target.ToString(), StringComparison.OrdinalIgnoreCase)
                                ? IcmpEchoStatus.Success
                                : errReply.Status;
                            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, st, errReply.Address, errReply.RoundtripTimeMs, errReply.Detail) { RoundtripMs = errReply.RoundtripMs };
                        }

                        if (udp.Poll(Math.Min(remaining, 25) * 1000, SelectMode.SelectError))
                        {
                            if (LinuxIcmpTransport.TryReadErrorQueue(udp, family, started.Elapsed, out errReply))
                            {
                                var st = errReply.Status == IcmpEchoStatus.DestinationUnreachable && string.Equals(errReply.Address, target.ToString(), StringComparison.OrdinalIgnoreCase)
                                    ? IcmpEchoStatus.Success
                                    : errReply.Status;
                                return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, st, errReply.Address, errReply.RoundtripTimeMs, errReply.Detail) { RoundtripMs = errReply.RoundtripMs };
                            }
                        }

                        await Task.Delay(1, token).ConfigureAwait(false);
                    }
                }

                if (OperatingSystem.IsMacOS() && macIcmp is not null)
                {
                    var recv = new byte[256];
                    var anyEp = new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timed.CancelAfter(timeoutMs);
                    try
                    {
                        var got = await macIcmp.ReceiveFromAsync(recv, SocketFlags.None, anyEp, timed.Token).ConfigureAwait(false);
                        var remote = (got.RemoteEndPoint as IPEndPoint)?.Address;
                        var parsed = ParseUdpIcmpError(recv.AsSpan(0, got.ReceivedBytes), family, started.Elapsed, remote, target);
                        if (parsed is not null)
                            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, parsed.Status, parsed.Address, parsed.RoundtripTimeMs, parsed.Detail) { RoundtripMs = parsed.RoundtripMs };
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.TimedOut, null, started.ElapsedMilliseconds, "TimedOut") { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };
                    }
                }

                // Windows without elevation: UDP intermediate hops require a raw socket (R-26).
                if (OperatingSystem.IsWindows())
                {
                    if (IPAddress.IsLoopback(target))
                        return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.Success, target.ToString(), started.ElapsedMilliseconds, null) { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };

                    return new IcmpTraceProbe(
                        ttl,
                        probe,
                        ProbeProtocol.Udp,
                        IcmpEchoStatus.ProtocolForbidden,
                        null,
                        started.ElapsedMilliseconds,
                        "UDP trace intermediate hops on Windows require administrator rights (raw ICMP socket). Use ICMP or enable privileged mode.")
                    {
                        RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
                    };
                }

                return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.TimedOut, null, started.ElapsedMilliseconds, "TimedOut") { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };
            }
            finally
            {
                macIcmp?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.Success, target.ToString(), started.ElapsedMilliseconds, null) { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };
        }
        catch (SocketException ex)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.Failed, null, started.ElapsedMilliseconds, ex.Message) { RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2) };
        }
    }

    internal static async Task<IcmpTraceProbe> TcpProbeCoreAsync(
        IPAddress target,
        int port,
        int timeoutMs,
        int ttl,
        int probe,
        int interfaceIndex,
        string? sourceAddress,
        CancellationToken token,
        bool discovery = false)
    {
        if (TraceProbeHookForTests is { } tcpHook)
            return await tcpHook(ProbeProtocol.Tcp, target, port, timeoutMs, ttl, probe, discovery, token).ConfigureAwait(false);

        var family = target.AddressFamily;
        var started = Stopwatch.StartNew();

        try
        {
            using var tcp = new Socket(family, SocketType.Stream, ProtocolType.Tcp);
            EgressBind.Apply(tcp, interfaceIndex, sourceAddress);
            tcp.Ttl = (short)Math.Clamp(ttl, 1, 255);

            if (OperatingSystem.IsLinux())
                LinuxIcmpTransport.EnableErrorQueue(tcp, family);

            using var timed = CancellationTokenSource.CreateLinkedTokenSource(token);
            timed.CancelAfter(timeoutMs);

            try
            {
                await tcp.ConnectAsync(new IPEndPoint(target, port), timed.Token).ConfigureAwait(false);
                return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.Success, target.ToString(), started.ElapsedMilliseconds, null)
                {
                    RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
                };
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // RST from destination means we reached the destination!
                return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.Success, target.ToString(), started.ElapsedMilliseconds, "ConnectionRefused")
                {
                    RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
                };
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !token.IsCancellationRequested)
            {
                if (OperatingSystem.IsLinux() && LinuxIcmpTransport.TryReadErrorQueue(tcp, family, started.Elapsed, out var errReply))
                {
                    return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, errReply.Status, errReply.Address, errReply.RoundtripTimeMs, errReply.Detail)
                    {
                        RoundtripMs = errReply.RoundtripMs
                    };
                }

                if (OperatingSystem.IsWindows())
                {
                    return new IcmpTraceProbe(
                        ttl,
                        probe,
                        ProbeProtocol.Tcp,
                        IcmpEchoStatus.ProtocolForbidden,
                        null,
                        started.ElapsedMilliseconds,
                        "TCP trace intermediate hops on Windows require administrator rights. Use ICMP or enable privileged mode.")
                    {
                        RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
                    };
                }

                return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.TimedOut, null, started.ElapsedMilliseconds, "TimedOut")
                {
                    RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
                };
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.Failed, null, started.ElapsedMilliseconds, ex.Message)
            {
                RoundtripMs = Math.Round(started.Elapsed.TotalMilliseconds, 2)
            };
        }
    }

    internal static IcmpProbeReply? ParseUdpIcmpError(ReadOnlySpan<byte> raw, AddressFamily family, TimeSpan elapsed, IPAddress? remote, IPAddress target)
    {
        var icmp = raw;
        if (family == AddressFamily.InterNetwork && raw.Length >= 20 && (raw[0] >> 4) == 4)
        {
            var ihl = (raw[0] & 0x0F) * 4;
            if (ihl < 20 || raw.Length < ihl + 8)
                return null;
            icmp = raw[ihl..];
        }

        if (icmp.Length < 8)
            return null;

        var type = icmp[0];
        var addr = remote?.ToString();
        var rttMs = (long)elapsed.TotalMilliseconds;
        var rttDouble = Math.Round(elapsed.TotalMilliseconds, 2);

        if ((family == AddressFamily.InterNetwork && type == 11) || (family == AddressFamily.InterNetworkV6 && type == 3))
            return new IcmpProbeReply(IcmpEchoStatus.TtlExpired, addr, rttMs, rttDouble, 0, false, false, false, "TtlExpired");

        if ((family == AddressFamily.InterNetwork && type == 3) || (family == AddressFamily.InterNetworkV6 && type == 1))
        {
            var reached = remote is not null && remote.Equals(target);
            return new IcmpProbeReply(reached ? IcmpEchoStatus.Success : IcmpEchoStatus.DestinationUnreachable, addr, rttMs, rttDouble, 0, false, false, false, reached ? null : "Unreachable");
        }

        return null;
    }

    // Internal helpers kept for existing test compatibility.
    internal static bool IsSilent(IcmpTraceProbe probe)
        => probe.Address is null && probe.Status is IcmpEchoStatus.TimedOut or IcmpEchoStatus.Failed or IcmpEchoStatus.ProtocolForbidden;

    internal static NetworkJobStatus DecideStatus(bool cancelled, bool reached, IReadOnlyList<IcmpTraceHop> hops)
    {
        if (cancelled) return NetworkJobStatus.Cancelled;
        if (reached || hops.Any(h => h.Address is not null)) return NetworkJobStatus.Success;
        return NetworkJobStatus.TimedOut;
    }

    internal static IcmpEchoStatus MapStatus(IPStatus status) => IcmpEchoEngine.MapStatus(status);
    internal static string? MapAddress(IPAddress? address) => IcmpEchoEngine.MapAddress(address);

    internal static async Task<IcmpTraceProbe> TcpProbeAsync(
        string target,
        int timeoutMs,
        int ttl,
        int probe,
        CancellationToken token,
        RouteFamily family = RouteFamily.All,
        int port = IcmpTraceOptions.DefaultTcpPort,
        int interfaceIndex = 0,
        string? sourceAddress = null)
    {
        IPAddress ip;
        try
        {
            ip = await IcmpTransportFactory.ResolveTargetAsync(target, family, sourceAddress, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.Failed, null, 0, "unresolved");
        }
        return await TcpProbeCoreAsync(ip, port, timeoutMs, ttl, probe, interfaceIndex, sourceAddress, token).ConfigureAwait(false);
    }

    internal static bool IsSilent(IcmpTraceHop hop)
        => hop.Address is null && hop.Probes.All(p => p.Status is IcmpEchoStatus.TimedOut or IcmpEchoStatus.Failed or IcmpEchoStatus.ProtocolForbidden);

    internal static async Task<IcmpTraceProbe> UdpProbeAsync(string target, int timeoutMs, int ttl, int probe, CancellationToken token)
    {
        IPAddress ip;
        try
        {
            ip = await IcmpTransportFactory.ResolveTargetAsync(target, RouteFamily.All, null, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Udp, IcmpEchoStatus.Failed, null, 0, "unresolved");
        }
        return await UdpProbeCoreAsync(ip, timeoutMs, ttl, probe, 0, null, token).ConfigureAwait(false);
    }

    internal static async Task<IcmpTraceProbe> TcpProbeAsync(string target, int port, int timeoutMs, int ttl, int probe, CancellationToken token)
    {
        IPAddress ip;
        try
        {
            ip = await IcmpTransportFactory.ResolveTargetAsync(target, RouteFamily.All, null, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Tcp, IcmpEchoStatus.Failed, null, 0, "unresolved");
        }
        return await TcpProbeCoreAsync(ip, port, timeoutMs, ttl, probe, 0, null, token).ConfigureAwait(false);
    }

    internal static async Task<IcmpTraceProbe> IcmpProbeAsync(Ping _, string target, byte[] buffer, int timeoutMs, int ttl, int probe, CancellationToken token)
    {
        IPAddress ip;
        try
        {
            ip = await IcmpTransportFactory.ResolveTargetAsync(target, RouteFamily.All, null, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new IcmpTraceProbe(ttl, probe, ProbeProtocol.Icmp, IcmpEchoStatus.Failed, null, 0, "unresolved");
        }
        return await IcmpProbeCoreAsync(ip, buffer, timeoutMs, ttl, probe, 0, null, token).ConfigureAwait(false);
    }
}
