using System.Diagnostics;
using System.Net;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class PathpingEngine
{
    public static NetworkJob<PathpingResult> Create(string target, PathpingOptions? options)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var o = options ?? new PathpingOptions();
        Guard(o);
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        TraceResolve.Guard(o.Family);
        TraceResolve.GuardLiteral(host, o.Family);
        var jobId = "pathping-" + HelperLog.NewId();
        return new NetworkJob<PathpingResult>(jobId, "pathping", (token, progress) => RunAsync(jobId, host, o, token, progress));
    }

    internal static void Guard(PathpingOptions o)
    {
        if (o.MaxHops is < 1 or > 255)
            throw new ArgumentOutOfRangeException(nameof(o.MaxHops), "MaxHops must be between 1 and 255.");
        if (o.ProbesPerHop is < 1 or > 30)
            throw new ArgumentOutOfRangeException(nameof(o.ProbesPerHop), "ProbesPerHop must be between 1 and 30.");
        if (o.SamplesPerHop is < PathpingOptions.MinSamplesPerHop or > PathpingOptions.MaxSamplesPerHop)
            throw new ArgumentOutOfRangeException(nameof(o.SamplesPerHop), $"SamplesPerHop must be between {PathpingOptions.MinSamplesPerHop} and {PathpingOptions.MaxSamplesPerHop}.");
        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        if (o.SampleInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.SampleInterval), "SampleInterval cannot be negative.");
        if (o.BufferSize is < IcmpEchoOptions.MinBufferSize or > IcmpEchoOptions.MaxBufferSize)
            throw new ArgumentOutOfRangeException(nameof(o.BufferSize), "BufferSize must be between 1 and 65500.");
        if (o.TcpPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(o.TcpPort), "TcpPort must be between 1 and 65535.");
        if (o.MaxDuration is { } d && d <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.MaxDuration), "MaxDuration must be greater than zero.");
    }

    internal static async Task<PathpingResult> RunAsync(
        string jobId,
        string target,
        PathpingOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        var started = Stopwatch.StartNew();
        using var boundedCts = options.MaxDuration is { } maxDur
            ? CancellationTokenSource.CreateLinkedTokenSource(token)
            : null;
        if (boundedCts is not null && options.MaxDuration is { } md)
            boundedCts.CancelAfter(md);
        var runToken = boundedCts?.Token ?? token;

        var walkJob = IcmpTraceEngine.Create(target, ToTrace(options));
        IcmpTraceResult walk;
        try
        {
            walk = await walkJob.RunAsync(runToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            walk = new IcmpTraceResult(jobId + "-walk", target, null, NetworkJobStatus.TimedOut, false, options.Protocol ?? ProbeProtocol.Icmp, 0, []);
        }

        var protocol = SettledProtocol(walk);
        var hops = new List<PathpingHop>();
        var cancelled = token.IsCancellationRequested;
        var needsElevation = walk.NeedsElevation;
        var targetIp = walk.ResolvedAddress is not null && IPAddress.TryParse(walk.ResolvedAddress, out var parsed)
            ? parsed
            : null;
        progress?.Report(new NetworkProgress
        {
            JobId = jobId,
            Phase = "Walk",
            Sent = walk.HopCount,
            Received = walk.Hops.Count(h => h.Address is not null),
            LastStatus = protocol.ToString()
        });

        foreach (var hop in walk.Hops)
        {
            if (token.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            if (options.MaxDuration is { } limit && started.Elapsed >= limit)
                break;

            var sampled = await SampleHopAsync(hop, targetIp, protocol, options, started, runToken, token).ConfigureAwait(false);
            hops.Add(sampled);
            options.OnHop?.Invoke(sampled);
            progress?.Report(new NetworkProgress
            {
                JobId = jobId,
                Phase = "Sample",
                Sequence = hop.Ttl,
                Sent = sampled.Samples,
                Received = sampled.Received,
                LastStatus = $"{sampled.Received}/{sampled.Samples}",
                LastRoundtripMs = sampled.AverageMs.HasValue ? (long)sampled.AverageMs.Value : null
            });
        }

        var withLinkLoss = ApplyLinkLoss(hops);
        var status = DecideStatus(cancelled, walk, withLinkLoss);
        IcmpEchoEngine.LogFinished(status, $"pathping job={jobId} target={target} hops={withLinkLoss.Count}");

        return new PathpingResult(
            jobId,
            target,
            walk.ResolvedAddress,
            status,
            walk.Reached,
            protocol,
            walk,
            withLinkLoss)
        {
            NeedsElevation = needsElevation
        };
    }

    private static async Task<PathpingHop> SampleHopAsync(
        IcmpTraceHop hop,
        IPAddress? targetIp,
        ProbeProtocol protocol,
        PathpingOptions options,
        Stopwatch started,
        CancellationToken runToken,
        CancellationToken callerToken)
    {
        if (string.IsNullOrWhiteSpace(hop.Address))
            return new PathpingHop(hop.Ttl, null, 0, 0, 0, 100.0, 0, null, null, null, hop.Name);

        var rtts = new List<long>();
        var sent = 0;
        var timeoutMs = (int)options.Timeout.TotalMilliseconds;
        var payload = new byte[options.BufferSize];
        Array.Fill(payload, (byte)'p');

        for (var i = 1; i <= options.SamplesPerHop; i++)
        {
            if (callerToken.IsCancellationRequested || runToken.IsCancellationRequested)
                break;
            if (options.MaxDuration is { } limit && started.Elapsed >= limit)
                break;

            try
            {
                if (protocol == ProbeProtocol.Icmp)
                {
                    var hopIp = IPAddress.Parse(hop.Address);
                    var reply = await IcmpTransportFactory.Current.SendAsync(
                        new IcmpProbeRequest(hopIp, payload, timeoutMs, 128, false, options.InterfaceIndex, options.SourceAddress, (hop.Ttl * 1000) + i),
                        runToken).ConfigureAwait(false);
                    sent++;
                    if (reply.Status == IcmpEchoStatus.Success)
                        rtts.Add(reply.RoundtripTimeMs);
                }
                else if (targetIp is not null)
                {
                    // R-34: UDP and TCP samples are sent to the target with the hop's TTL.
                    var probe = protocol == ProbeProtocol.Udp
                        ? await IcmpTraceEngine.UdpProbeCoreAsync(targetIp, timeoutMs, hop.Ttl, i, options.InterfaceIndex, options.SourceAddress, runToken).ConfigureAwait(false)
                        : await IcmpTraceEngine.TcpProbeCoreAsync(targetIp, options.TcpPort, timeoutMs, hop.Ttl, i, options.InterfaceIndex, options.SourceAddress, runToken).ConfigureAwait(false);
                    sent++;
                    if (SampleHit(probe))
                        rtts.Add(probe.RoundtripTimeMs);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (i < options.SamplesPerHop && options.SampleInterval > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(options.SampleInterval, runToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        var received = rtts.Count;
        var lost = Math.Max(0, sent - received);
        var hopLoss = sent == 0 ? 0 : Math.Round(100.0 * lost / sent, 2);
        long? min = received > 0 ? rtts.Min() : null;
        long? max = received > 0 ? rtts.Max() : null;
        double? avg = received > 0 ? Math.Round(rtts.Average(), 2) : null;

        return new PathpingHop(
            hop.Ttl,
            hop.Address,
            sent,
            received,
            lost,
            hopLoss,
            0,
            min,
            max,
            avg,
            hop.Name);
    }

    internal static ProbeProtocol SettledProtocol(IcmpTraceResult walk)
        => walk.ProbeProtocol;

    internal static bool SampleHit(IcmpTraceProbe probe)
        => probe.Status is IcmpEchoStatus.Success or IcmpEchoStatus.TtlExpired;

    internal static IReadOnlyList<PathpingHop> ApplyLinkLoss(IReadOnlyList<PathpingHop> hops)
    {
        var rows = new PathpingHop[hops.Count];
        for (var i = 0; i < hops.Count; i++)
        {
            var hop = hops[i];
            var link = 0d;
            if (i + 1 < hops.Count)
                link = LinkLossPercent(hop.HopLossPercent, hops[i + 1].HopLossPercent);
            rows[i] = hop with { LinkLossPercent = link };
        }

        return rows;
    }

    internal static double LinkLossPercent(double thisHopLossPercent, double nextHopLossPercent)
        => Math.Max(0, nextHopLossPercent - thisHopLossPercent);

    private static IcmpTraceOptions ToTrace(PathpingOptions o)
        => new()
        {
            MaxHops = o.MaxHops,
            ProbesPerHop = o.ProbesPerHop,
            Timeout = o.Timeout,
            BufferSize = o.BufferSize,
            PreferUdp = o.PreferUdp,
            Protocol = o.Protocol,
            ResolveNames = o.ResolveNames,
            TcpPort = o.TcpPort,
            InterfaceIndex = o.InterfaceIndex,
            SourceAddress = o.SourceAddress,
            Family = o.Family,
            OnHop = o.OnWalkHop
        };

    private static NetworkJobStatus DecideStatus(bool cancelled, IcmpTraceResult walk, IReadOnlyList<PathpingHop> hops)
    {
        if (cancelled)
            return NetworkJobStatus.Cancelled;
        if (walk.Reached || hops.Any(h => h.Received > 0))
            return NetworkJobStatus.Success;
        return walk.Status;
    }
}
