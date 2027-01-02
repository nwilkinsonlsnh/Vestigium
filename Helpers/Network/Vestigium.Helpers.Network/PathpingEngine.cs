using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class PathpingEngine
{
    internal const string MinSampleIntervalMessage =
        "SampleInterval must be at least 1 ms when SamplesPerHop is greater than 1 (at most 1,000 samples per second per hop).";

    private static readonly TimeSpan MaxDelayChunk = TimeSpan.FromDays(1);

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
        if (o.ParallelHops is < PathpingOptions.MinParallelHops or > PathpingOptions.MaxParallelHops)
            throw new ArgumentOutOfRangeException(nameof(o.ParallelHops), $"ParallelHops must be between {PathpingOptions.MinParallelHops} and {PathpingOptions.MaxParallelHops}.");
        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        if (o.SampleInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.SampleInterval), "SampleInterval cannot be negative.");
        if (o.SamplesPerHop > 1 && o.SampleInterval < PathpingOptions.MinSampleInterval)
            throw new ArgumentOutOfRangeException(nameof(o.SampleInterval), MinSampleIntervalMessage);
        if (o.BufferSize is < IcmpEchoOptions.MinBufferSize or > IcmpEchoOptions.MaxBufferSize)
            throw new ArgumentOutOfRangeException(nameof(o.BufferSize), "BufferSize must be between 1 and 65500.");
        if (o.TcpPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(o.TcpPort), "TcpPort must be between 1 and 65535.");
        if (o.MaxDuration is { } d && d <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.MaxDuration), "MaxDuration must be greater than zero.");
    }

    private sealed class PathpingTimings
    {
        private readonly object _gate = new();
        private TimeSpan? _discoveryStart;
        private TimeSpan? _discoveryEnd;
        private TimeSpan? _samplingStart;
        private TimeSpan? _samplingEnd;

        public void RecordDiscoveryStart(TimeSpan elapsed)
        {
            lock (_gate)
            {
                if (_discoveryStart is null || elapsed < _discoveryStart.Value)
                    _discoveryStart = elapsed;
            }
        }

        public void RecordDiscoveryEnd(TimeSpan elapsed)
        {
            lock (_gate)
            {
                if (_discoveryEnd is null || elapsed > _discoveryEnd.Value)
                    _discoveryEnd = elapsed;
            }
        }

        public void RecordSampleStart(TimeSpan elapsed)
        {
            lock (_gate)
            {
                if (_samplingStart is null || elapsed < _samplingStart.Value)
                    _samplingStart = elapsed;
                if (_samplingEnd is null || elapsed > _samplingEnd.Value)
                    _samplingEnd = elapsed;
            }
        }

        public void RecordSampleEnd(TimeSpan elapsed)
        {
            lock (_gate)
            {
                if (_samplingEnd is null || elapsed > _samplingEnd.Value)
                    _samplingEnd = elapsed;
            }
        }

        public TimeSpan DiscoveryElapsed
        {
            get
            {
                lock (_gate)
                {
                    if (_discoveryStart is null || _discoveryEnd is null)
                        return TimeSpan.Zero;
                    var diff = _discoveryEnd.Value - _discoveryStart.Value;
                    return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
                }
            }
        }

        public TimeSpan SamplingElapsed
        {
            get
            {
                lock (_gate)
                {
                    if (_samplingStart is null || _samplingEnd is null)
                        return TimeSpan.Zero;
                    var diff = _samplingEnd.Value - _samplingStart.Value;
                    return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
                }
            }
        }
    }

    private abstract record CoordinatorEvent;
    private sealed record ProtocolSettledEvent(ProbeProtocol Protocol, IPAddress TargetIp) : CoordinatorEvent;
    private sealed record HopDiscoveredEvent(IcmpTraceHop Hop, bool Reached) : CoordinatorEvent;
    private sealed record HopAddressFoundEvent(IcmpTraceHop Hop, bool Reached) : CoordinatorEvent;
    private sealed record SampleFinishedEvent(int Ttl, PathpingHop? Hop, Exception? Error) : CoordinatorEvent;
    private sealed record WalkFinishedEvent(IcmpTraceResult Walk) : CoordinatorEvent;

    internal static async Task<PathpingResult> RunAsync(
        string jobId,
        string target,
        PathpingOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        Guard(options);
        var parallelHops = options.ParallelHops;
        var started = Stopwatch.StartNew();
        var timings = new PathpingTimings();
        using var boundedCts = options.MaxDuration is { } maxDur
            ? CancellationTokenSource.CreateLinkedTokenSource(token)
            : null;
        if (boundedCts is not null && options.MaxDuration is { } md)
            boundedCts.CancelAfter(md);
        var runToken = boundedCts?.Token ?? token;
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);

        var events = Channel.CreateUnbounded<CoordinatorEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        var handoff = new PathpingElevationHandoff
        {
            OnProtocolSettled = (proto, ip) => events.Writer.TryWrite(new ProtocolSettledEvent(proto, ip)),
            OnHopDiscovered = (hop, reached) => events.Writer.TryWrite(new HopDiscoveredEvent(hop, reached)),
            OnHopAddressFound = (hop, reached) => events.Writer.TryWrite(new HopAddressFoundEvent(hop, reached)),
            Clock = started,
            LookupCancellation = runToken
        };

        var walkJob = IcmpTraceEngine.Create(target, ToTrace(options, parallelHops, handoff));
        var walkTask = RunWalkAsync(walkJob, jobId, target, options, started, timings, workCts.Token, token, events.Writer);

        ProbeProtocol? settledProtocol = null;
        IPAddress? targetIp = null;
        IcmpTraceResult? walk = null;
        var reachedTtl = int.MaxValue;
        var walkDone = false;

        var discoveredAnswering = new HashSet<int>();
        var finishedAnswering = 0;
        var pendingQueue = new List<IcmpTraceHop>();
        var running = new Dictionary<int, (Task Task, CancellationTokenSource Cts)>();
        var completedSlots = new Dictionary<int, PathpingHop>();
        var emittedTtls = new HashSet<int>();
        var emittedHops = new List<PathpingHop>();
        var nextEmitTtl = 1;

        bool CanStartSampling()
        {
            if (token.IsCancellationRequested || runToken.IsCancellationRequested || workCts.IsCancellationRequested)
                return false;
            if (options.MaxDuration is { } limit && started.Elapsed >= limit)
                return false;
            return settledProtocol.HasValue;
        }

        void FlushOrderedOnHop()
        {
            while (nextEmitTtl <= reachedTtl && completedSlots.TryGetValue(nextEmitTtl, out var ready))
            {
                if (emittedTtls.Add(ready.Ttl))
                {
                    emittedHops.Add(ready);
                    options.OnHop?.Invoke(ready);
                }

                nextEmitTtl++;
            }
        }

        void AcceptDiscoveredHop(IcmpTraceHop hop, bool reached)
        {
            if (reached && hop.Ttl < reachedTtl)
            {
                reachedTtl = hop.Ttl;
                pendingQueue.RemoveAll(h => h.Ttl > reachedTtl);
                discoveredAnswering.RemoveWhere(ttl => ttl > reachedTtl);
                foreach (var ttl in running.Keys.Where(t => t > reachedTtl).ToList())
                {
                    try { running[ttl].Cts.Cancel(); } catch (ObjectDisposedException) { }
                }
                foreach (var ttl in completedSlots.Keys.Where(t => t > reachedTtl).ToList())
                    completedSlots.Remove(ttl);
            }

            if (hop.Ttl > reachedTtl)
                return;

            if (string.IsNullOrWhiteSpace(hop.Address))
            {
                if (!completedSlots.ContainsKey(hop.Ttl))
                {
                    var silent = new PathpingHop(hop.Ttl, null, 0, 0, 0, 100.0, null, null, null, null, hop.Name);
                    completedSlots[hop.Ttl] = silent;
                    options.OnHopCompleted?.Invoke(silent);
                    FlushOrderedOnHop();
                }
            }
            else if (!completedSlots.ContainsKey(hop.Ttl) && !running.ContainsKey(hop.Ttl) && pendingQueue.All(h => h.Ttl != hop.Ttl))
            {
                discoveredAnswering.Add(hop.Ttl);
                pendingQueue.Add(hop);
                StartQueuedHops();
            }
        }

        void StartQueuedHops()
        {
            while (running.Count < parallelHops && pendingQueue.Count > 0 && CanStartSampling())
            {
                var hop = pendingQueue[0];
                pendingQueue.RemoveAt(0);
                if (hop.Ttl > reachedTtl || completedSlots.ContainsKey(hop.Ttl) || running.ContainsKey(hop.Ttl))
                    continue;

                var hopCts = CancellationTokenSource.CreateLinkedTokenSource(workCts.Token);
                var proto = settledProtocol!.Value;
                var ip = targetIp;
                var task = RunSampleTaskAsync(hop, ip, proto, options, started, timings, hopCts.Token, token, events.Writer, handoff);
                running[hop.Ttl] = (task, hopCts);
            }
        }

        try
        {
            while (!walkDone || running.Count > 0 || (pendingQueue.Count > 0 && CanStartSampling()))
            {
                var ev = await events.Reader.ReadAsync(CancellationToken.None).ConfigureAwait(false);
                switch (ev)
                {
                    case ProtocolSettledEvent ps:
                        settledProtocol = ps.Protocol;
                        targetIp = ps.TargetIp;
                        StartQueuedHops();
                        break;

                    case HopAddressFoundEvent early:
                        AcceptDiscoveredHop(early.Hop, early.Reached);
                        break;

                    case HopDiscoveredEvent hd:
                        AcceptDiscoveredHop(hd.Hop, hd.Reached);
                        break;

                    case SampleFinishedEvent sf:
                        if (running.Remove(sf.Ttl, out var entry))
                            entry.Cts.Dispose();

                        if (sf.Error is not null)
                        {
                            if (sf.Ttl <= reachedTtl)
                                throw sf.Error;
                            StartQueuedHops();
                            break;
                        }

                        if (sf.Hop is { } sampled && sf.Ttl <= reachedTtl)
                        {
                            completedSlots[sf.Ttl] = sampled;
                            options.OnHopCompleted?.Invoke(sampled);

                            if (!string.IsNullOrWhiteSpace(sampled.Address))
                            {
                                finishedAnswering++;
                                var known = Math.Max(discoveredAnswering.Count, finishedAnswering);
                                progress?.Report(new NetworkProgress
                                {
                                    JobId = jobId,
                                    Phase = "Sample",
                                    Sequence = sampled.Ttl,
                                    Sent = finishedAnswering,
                                    Received = known,
                                    LastStatus = $"{sampled.Received}/{sampled.Samples}",
                                    LastRoundtripMs = sampled.AverageMs.HasValue ? (long)sampled.AverageMs.Value : null
                                });
                            }

                            FlushOrderedOnHop();
                        }

                        StartQueuedHops();
                        break;

                    case WalkFinishedEvent wf:
                        walkDone = true;
                        walk = wf.Walk;

                        if (handoff.Required)
                        {
                            pendingQueue.Clear();
                            break;
                        }

                        if (!settledProtocol.HasValue)
                        {
                            settledProtocol = SettledProtocol(walk);
                            if (IPAddress.TryParse(walk.ResolvedAddress, out var parsedIp))
                                targetIp = parsedIp;
                        }

                        if (walk.Reached && walk.Hops.Count > 0)
                        {
                            var finalTtl = walk.Hops[^1].Ttl;
                            if (finalTtl < reachedTtl)
                            {
                                reachedTtl = finalTtl;
                                pendingQueue.RemoveAll(h => h.Ttl > reachedTtl);
                                discoveredAnswering.RemoveWhere(ttl => ttl > reachedTtl);
                                foreach (var ttl in running.Keys.Where(t => t > reachedTtl).ToList())
                                {
                                    try { running[ttl].Cts.Cancel(); } catch (ObjectDisposedException) { }
                                }
                                foreach (var ttl in completedSlots.Keys.Where(t => t > reachedTtl).ToList())
                                    completedSlots.Remove(ttl);
                            }
                        }

                        foreach (var wh in walk.Hops)
                        {
                            if (wh.Ttl > reachedTtl)
                                continue;

                            if (string.IsNullOrWhiteSpace(wh.Address))
                            {
                                if (!completedSlots.ContainsKey(wh.Ttl))
                                {
                                    var silent = new PathpingHop(wh.Ttl, null, 0, 0, 0, 100.0, null, null, null, null, wh.Name);
                                    completedSlots[wh.Ttl] = silent;
                                    options.OnHopCompleted?.Invoke(silent);
                                }
                            }
                            else if (!completedSlots.ContainsKey(wh.Ttl) && !running.ContainsKey(wh.Ttl) && pendingQueue.All(h => h.Ttl != wh.Ttl))
                            {
                                discoveredAnswering.Add(wh.Ttl);
                                pendingQueue.Add(wh);
                            }
                        }

                        FlushOrderedOnHop();
                        StartQueuedHops();
                        break;
                }

                if (walkDone && handoff.Required && running.Count == 0)
                    break;
            }
        }
        catch (Exception)
        {
            await workCts.CancelAsync().ConfigureAwait(false);
            try { await walkTask.ConfigureAwait(false); } catch { }
            foreach (var (_, (_, cts)) in running)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            try { await Task.WhenAll(running.Values.Select(v => v.Task)).ConfigureAwait(false); } catch { }
            foreach (var (_, (_, cts)) in running)
                cts.Dispose();
            throw;
        }

        if (handoff.Required)
            return await RunElevatedAsync(jobId, target, options, parallelHops, started, token, runToken, progress).ConfigureAwait(false);

        walk ??= await walkTask.ConfigureAwait(false);
        var protocol = settledProtocol ?? SettledProtocol(walk);

        // Flush any remaining completed hops in hop order (for example if cancelled with a gap).
        foreach (var kv in completedSlots.Where(kv => kv.Key <= reachedTtl).OrderBy(kv => kv.Key))
        {
            if (emittedTtls.Add(kv.Key))
            {
                emittedHops.Add(kv.Value);
                options.OnHop?.Invoke(kv.Value);
            }
        }

        emittedHops.Sort((a, b) => a.Ttl.CompareTo(b.Ttl));

        if (!token.IsCancellationRequested && !runToken.IsCancellationRequested)
            await WaitForHopLookupsAsync(handoff).ConfigureAwait(false);

        for (var i = 0; i < emittedHops.Count; i++)
            emittedHops[i] = AttachHopDetails(emittedHops[i], handoff);

        var walkHops = walk.Hops.Select(h => AttachWalkDetails(h, handoff)).ToList();
        walk = walk with { Hops = walkHops };

        var withLinkLoss = ApplyLinkLoss(emittedHops);
        // Read cancellation after the reverse-DNS wait. A caller cancel during that wait
        // ends the wait, and the result must still be Cancelled.
        var cancelled = token.IsCancellationRequested;
        var status = DecideStatus(cancelled, walk, withLinkLoss);
        var totalElapsed = started.Elapsed;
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
            NeedsElevation = walk.NeedsElevation,
            DiscoveryElapsed = timings.DiscoveryElapsed,
            SamplingElapsed = timings.SamplingElapsed,
            TotalElapsed = totalElapsed
        };
    }

    private static async Task<IcmpTraceResult> RunWalkAsync(
        NetworkJob<IcmpTraceResult> walkJob,
        string jobId,
        string target,
        PathpingOptions options,
        Stopwatch started,
        PathpingTimings timings,
        CancellationToken workToken,
        CancellationToken callerToken,
        ChannelWriter<CoordinatorEvent> writer)
    {
        IcmpTraceResult walk;
        timings.RecordDiscoveryStart(started.Elapsed);
        try
        {
            walk = await walkJob.RunAsync(workToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            walk = new IcmpTraceResult(jobId + "-walk", target, null, NetworkJobStatus.TimedOut, false, options.Protocol ?? ProbeProtocol.Icmp, 0, []);
        }
        catch (OperationCanceledException)
        {
            walk = new IcmpTraceResult(jobId + "-walk", target, null, NetworkJobStatus.Cancelled, false, options.Protocol ?? ProbeProtocol.Icmp, 0, []);
        }
        finally
        {
            timings.RecordDiscoveryEnd(started.Elapsed);
        }

        writer.TryWrite(new WalkFinishedEvent(walk));
        return walk;
    }

    private static async Task RunSampleTaskAsync(
        IcmpTraceHop hop,
        IPAddress? targetIp,
        ProbeProtocol protocol,
        PathpingOptions options,
        Stopwatch started,
        PathpingTimings timings,
        CancellationToken runToken,
        CancellationToken callerToken,
        ChannelWriter<CoordinatorEvent> writer,
        PathpingElevationHandoff handoff)
    {
        try
        {
            var sampled = await SampleHopAsync(hop, targetIp, protocol, options, started, timings, runToken, callerToken, handoff).ConfigureAwait(false);
            writer.TryWrite(new SampleFinishedEvent(hop.Ttl, sampled, null));
        }
        catch (Exception ex)
        {
            writer.TryWrite(new SampleFinishedEvent(hop.Ttl, null, ex));
        }
    }

    private static async Task<PathpingResult> RunElevatedAsync(
        string jobId,
        string target,
        PathpingOptions options,
        int parallelHops,
        Stopwatch started,
        CancellationToken token,
        CancellationToken runToken,
        IProgress<NetworkProgress>? progress)
    {
        int? maxDurationMs = null;
        if (options.MaxDuration is { } limit)
        {
            var remaining = (int)Math.Floor((limit - started.Elapsed).TotalMilliseconds);
            if (remaining < 100)
            {
                var timedOutWalk = new IcmpTraceResult(jobId + "-walk", target, null, NetworkJobStatus.TimedOut, false, ProbeProtocol.Icmp, 0, []);
                return new PathpingResult(jobId, target, null, NetworkJobStatus.TimedOut, false, ProbeProtocol.Icmp, timedOutWalk, [])
                {
                    NeedsElevation = true,
                    TotalElapsed = started.Elapsed
                };
            }

            maxDurationMs = remaining;
        }

        var request = new PathpingElevationRequest(
            target,
            options.MaxHops,
            options.ProbesPerHop,
            options.SamplesPerHop,
            (int)options.Timeout.TotalMilliseconds,
            (int)options.SampleInterval.TotalMilliseconds,
            options.BufferSize,
            options.PreferUdp,
            ProbeProtocol.Icmp,
            options.ResolveNames,
            options.TcpPort,
            options.InterfaceIndex,
            options.SourceAddress,
            options.Family,
            maxDurationMs)
        {
            ParallelHops = parallelHops,
            SampleIntervalTicks = options.SampleInterval.Ticks
        };

        var receivedByTtl = new Dictionary<int, PathpingHop>();
        var emittedTtls = new HashSet<int>();
        var nextEmitTtl = 1;
        var walkKnownAnswering = 0;
        var finishedAnswering = 0;
        var gate = new object();
        var closed = false;

        void OnProgress(object item)
        {
            lock (gate)
            {
                if (closed)
                    return;

                if (item is PathpingHop hop)
                {
                    receivedByTtl[hop.Ttl] = hop;
                    options.OnHopCompleted?.Invoke(hop);

                    if (!string.IsNullOrWhiteSpace(hop.Address))
                    {
                        finishedAnswering++;
                        var known = Math.Max(walkKnownAnswering, finishedAnswering);
                        progress?.Report(new NetworkProgress
                        {
                            JobId = jobId,
                            Phase = "Sample",
                            Sequence = hop.Ttl,
                            Sent = finishedAnswering,
                            Received = known,
                            LastStatus = $"{hop.Received}/{hop.Samples}",
                            LastRoundtripMs = hop.AverageMs.HasValue ? (long)hop.AverageMs.Value : null
                        });
                    }

                    while (receivedByTtl.TryGetValue(nextEmitTtl, out var ready))
                    {
                        if (emittedTtls.Add(ready.Ttl))
                            options.OnHop?.Invoke(ready);
                        nextEmitTtl++;
                    }
                }
                else if (item is IcmpTraceHop walkHop)
                {
                    if (!string.IsNullOrWhiteSpace(walkHop.Address))
                        walkKnownAnswering++;
                    options.OnWalkHop?.Invoke(walkHop);
                }
            }
        }

        try
        {
            var result = await NetworkElevation.Current!.ExecuteAsync<PathpingElevationRequest, PathpingResult>(
                NetworkOperation.Pathping,
                request,
                OnProgress,
                runToken).ConfigureAwait(false);
            lock (gate)
            {
                closed = true;
                foreach (var kv in receivedByTtl.OrderBy(kv => kv.Key))
                {
                    if (emittedTtls.Add(kv.Key))
                        options.OnHop?.Invoke(kv.Value);
                }
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            List<PathpingHop> partial;
            lock (gate)
            {
                closed = true;
                partial = receivedByTtl.Values.OrderBy(h => h.Ttl).ToList();
                foreach (var h in partial)
                {
                    if (emittedTtls.Add(h.Ttl))
                        options.OnHop?.Invoke(h);
                }
            }

            var withLinkLoss = ApplyLinkLoss(partial);
            var status = token.IsCancellationRequested ? NetworkJobStatus.Cancelled : NetworkJobStatus.TimedOut;
            var walk = new IcmpTraceResult(jobId + "-walk", target, null, status, false, ProbeProtocol.Icmp, 0, []);
            return new PathpingResult(jobId, target, null, status, false, ProbeProtocol.Icmp, walk, withLinkLoss)
            {
                NeedsElevation = true,
                TotalElapsed = started.Elapsed
            };
        }
    }

    private static async Task<PathpingHop> SampleHopAsync(
        IcmpTraceHop hop,
        IPAddress? targetIp,
        ProbeProtocol protocol,
        PathpingOptions options,
        Stopwatch started,
        PathpingTimings timings,
        CancellationToken runToken,
        CancellationToken callerToken,
        PathpingElevationHandoff handoff)
    {
        if (string.IsNullOrWhiteSpace(hop.Address))
            return new PathpingHop(hop.Ttl, null, 0, 0, 0, 100.0, null, null, null, null, hop.Name);

        var timeoutMs = (int)options.Timeout.TotalMilliseconds;
        var payload = new byte[options.BufferSize];
        Array.Fill(payload, (byte)'p');
        var hopIp = protocol == ProbeProtocol.Icmp ? IPAddress.Parse(hop.Address) : null;
        var hopClock = Stopwatch.StartNew();
        var hopTiming = handoff.HopTimings.GetOrAdd(hop.Ttl, _ => new PathpingHopTiming());
        var recordedStart = false;
        var interval = options.SampleInterval;
        var sampleTasks = new List<Task<(bool Sent, long? IntRtt, PathpingSample? Sample)>>(options.SamplesPerHop);

        for (var i = 1; i <= options.SamplesPerHop; i++)
        {
            if (i > 1 && interval > TimeSpan.Zero)
            {
                var targetTicks = (Int128)interval.Ticks * (i - 1);
                while (true)
                {
                    if (callerToken.IsCancellationRequested || runToken.IsCancellationRequested)
                        break;
                    if (options.MaxDuration is { } lim && started.Elapsed >= lim)
                        break;

                    var remainingTicks = targetTicks - hopClock.Elapsed.Ticks;
                    if (remainingTicks <= 0)
                        break;

                    var delay = remainingTicks > MaxDelayChunk.Ticks
                        ? MaxDelayChunk
                        : TimeSpan.FromTicks((long)remainingTicks);

                    try
                    {
                        await Task.Delay(delay, runToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            if (callerToken.IsCancellationRequested || runToken.IsCancellationRequested)
                break;
            if (options.MaxDuration is { } limit && started.Elapsed >= limit)
                break;

            var sampleIndex = i;
            var sentOffset = started.Elapsed;
            if (!recordedStart)
            {
                hopTiming.RecordSamplingStarted(sentOffset);
                recordedStart = true;
            }
            timings.RecordSampleStart(sentOffset);
            var sentOffsetMs = Math.Round(sentOffset.TotalMilliseconds, 3);

            if (protocol == ProbeProtocol.Icmp)
            {
                sampleTasks.Add(SendIcmpSampleAsync(hopIp!, payload, timeoutMs, hop.Ttl, sampleIndex, sentOffsetMs, options, started, timings, runToken));
            }
            else if (targetIp is not null)
            {
                sampleTasks.Add(SendFallbackSampleAsync(targetIp, protocol, timeoutMs, hop, sampleIndex, sentOffsetMs, options, started, timings, runToken));
            }
        }

        var sent = 0;
        var rtts = new List<long>(sampleTasks.Count);
        var sampleDetails = new List<PathpingSample>(sampleTasks.Count);
        if (sampleTasks.Count > 0)
        {
            var outcomes = await Task.WhenAll(sampleTasks).ConfigureAwait(false);
            foreach (var outcome in outcomes)
            {
                if (!outcome.Sent)
                    continue;
                sent++;
                if (outcome.IntRtt.HasValue)
                    rtts.Add(outcome.IntRtt.Value);
                if (outcome.Sample is not null)
                    sampleDetails.Add(outcome.Sample);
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
            null,
            min,
            max,
            avg,
            hop.Name ?? hopTiming.CompletedName)
        {
            SampleDetails = sampleDetails,
            DiscoveryElapsed = hopTiming.DiscoveryElapsed,
            LookupElapsed = hopTiming.LookupElapsed,
            SamplingStarted = hopTiming.SamplingStarted,
            SamplingElapsed = recordedStart && hopTiming.SamplingStarted is { } sampleStart ? started.Elapsed - sampleStart : null
        };
    }

    private static async Task WaitForHopLookupsAsync(PathpingElevationHandoff handoff)
    {
        var tasks = handoff.HopTimings.Values
            .Select(t => t.LookupTask)
            .Where(t => t is not null)
            .Cast<Task<string?>>()
            .ToArray();
        if (tasks.Length == 0)
            return;
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static PathpingHop AttachHopDetails(PathpingHop hop, PathpingElevationHandoff handoff)
    {
        if (!handoff.HopTimings.TryGetValue(hop.Ttl, out var timing))
            return hop;
        return hop with
        {
            Name = hop.Name ?? timing.CompletedName,
            DiscoveryElapsed = timing.DiscoveryElapsed ?? hop.DiscoveryElapsed,
            LookupElapsed = timing.LookupElapsed ?? hop.LookupElapsed,
            SamplingStarted = hop.SamplingStarted ?? timing.SamplingStarted,
            SamplingElapsed = hop.SamplingElapsed ?? timing.SamplingElapsed
        };
    }

    private static IcmpTraceHop AttachWalkDetails(IcmpTraceHop hop, PathpingElevationHandoff handoff)
    {
        if (!handoff.HopTimings.TryGetValue(hop.Ttl, out var timing))
            return hop;
        return hop with { Name = hop.Name ?? timing.CompletedName };
    }

    internal static PathpingSampleStatus MapSampleStatus(IcmpEchoStatus status, bool acceptTtlExpired) => status switch
    {
        IcmpEchoStatus.Success => PathpingSampleStatus.Success,
        IcmpEchoStatus.TtlExpired when acceptTtlExpired => PathpingSampleStatus.Success,
        IcmpEchoStatus.TimedOut => PathpingSampleStatus.TimedOut,
        IcmpEchoStatus.DestinationUnreachable => PathpingSampleStatus.DestinationUnreachable,
        IcmpEchoStatus.ProtocolForbidden => PathpingSampleStatus.ProtocolForbidden,
        _ => PathpingSampleStatus.Failed
    };

    private static async Task<(bool Sent, long? IntRtt, PathpingSample? Sample)> SendIcmpSampleAsync(
        IPAddress hopIp,
        byte[] payload,
        int timeoutMs,
        int ttl,
        int sampleIndex,
        double sentOffsetMs,
        PathpingOptions options,
        Stopwatch started,
        PathpingTimings timings,
        CancellationToken runToken)
    {
        var sequence = (ttl * 1000) + sampleIndex;
        try
        {
            var reply = await IcmpTransportFactory.Current.SendSampleAsync(
                new IcmpProbeRequest(hopIp, payload, timeoutMs, 128, false, options.InterfaceIndex, options.SourceAddress, sequence),
                runToken).ConfigureAwait(false);
            var sampleStatus = MapSampleStatus(reply.Status, acceptTtlExpired: false);
            var isHit = sampleStatus == PathpingSampleStatus.Success;
            double? rttDouble = isHit ? Math.Round(reply.RoundtripMs, 2) : null;
            long? rttLong = isHit ? reply.RoundtripTimeMs : null;
            var completed = Math.Round(started.Elapsed.TotalMilliseconds, 3);
            var sample = new PathpingSample(sequence, sentOffsetMs, rttDouble, sampleStatus) { CompletedOffsetMs = completed };
            return (true, rttLong, sample);
        }
        catch (OperationCanceledException)
        {
            return (false, null, null);
        }
        finally
        {
            timings.RecordSampleEnd(started.Elapsed);
        }
    }

    private static async Task<(bool Sent, long? IntRtt, PathpingSample? Sample)> SendFallbackSampleAsync(
        IPAddress targetIp,
        ProbeProtocol protocol,
        int timeoutMs,
        IcmpTraceHop hop,
        int i,
        double sentOffsetMs,
        PathpingOptions options,
        Stopwatch started,
        PathpingTimings timings,
        CancellationToken runToken)
    {
        var sequence = (hop.Ttl * 1000) + i;
        try
        {
            // R-34: UDP and TCP samples are sent to the target with the hop's TTL.
            var probe = protocol == ProbeProtocol.Udp
                ? await IcmpTraceEngine.UdpProbeCoreAsync(targetIp, timeoutMs, hop.Ttl, i, options.InterfaceIndex, options.SourceAddress, runToken).ConfigureAwait(false)
                : await IcmpTraceEngine.TcpProbeCoreAsync(targetIp, options.TcpPort, timeoutMs, hop.Ttl, i, options.InterfaceIndex, options.SourceAddress, runToken).ConfigureAwait(false);
            var isHit = SampleHit(probe);
            var sampleStatus = MapSampleStatus(probe.Status, acceptTtlExpired: true);
            double? rttDouble = isHit ? Math.Round(probe.RoundtripMs > 0 ? probe.RoundtripMs : probe.RoundtripTimeMs, 2) : null;
            long? rttLong = isHit ? probe.RoundtripTimeMs : null;
            var completed = Math.Round(started.Elapsed.TotalMilliseconds, 3);
            var sample = new PathpingSample(sequence, sentOffsetMs, rttDouble, sampleStatus) { CompletedOffsetMs = completed };
            return (true, rttLong, sample);
        }
        catch (OperationCanceledException)
        {
            return (false, null, null);
        }
        finally
        {
            timings.RecordSampleEnd(started.Elapsed);
        }
    }

    internal static ProbeProtocol SettledProtocol(IcmpTraceResult walk)
        => walk.ProbeProtocol;

    internal static bool SampleHit(IcmpTraceProbe probe)
        => probe.Status is IcmpEchoStatus.Success or IcmpEchoStatus.TtlExpired;

    internal static IReadOnlyList<PathpingHop> ApplyLinkLoss(IReadOnlyList<PathpingHop> hops)
    {
        var count = hops.Count;
        var nextAnswering = new PathpingHop?[count];
        PathpingHop? latest = null;
        for (var i = count - 1; i >= 0; i--)
        {
            nextAnswering[i] = latest;
            if (hops[i].Received > 0)
                latest = hops[i];
        }

        var output = new List<PathpingHop>(count);
        for (var i = 0; i < count; i++)
        {
            var cur = hops[i];
            var next = nextAnswering[i];
            if (cur.Received == 0)
            {
                var status = next is not null ? PathpingHopStatus.NoDirectReply : PathpingHopStatus.NoReply;
                output.Add(cur with
                {
                    LinkLossPercent = null,
                    Status = status,
                    RateLimitSuspected = false
                });
            }
            else if (next is null)
            {
                output.Add(cur with
                {
                    LinkLossPercent = null,
                    Status = PathpingHopStatus.Responding,
                    RateLimitSuspected = false
                });
            }
            else
            {
                var linkLoss = LinkLossPercent(cur.HopLossPercent, next.HopLossPercent);
                var rateLimit = cur.HopLossPercent > 0 && cur.HopLossPercent < 100 && next.HopLossPercent < cur.HopLossPercent;
                output.Add(cur with
                {
                    LinkLossPercent = linkLoss,
                    Status = PathpingHopStatus.Responding,
                    RateLimitSuspected = rateLimit
                });
            }
        }
        return output;
    }

    internal static double LinkLossPercent(double thisHopLossPercent, double nextHopLossPercent)
        => Math.Round(Math.Max(0, nextHopLossPercent - thisHopLossPercent), 2);

    private static IcmpTraceOptions ToTrace(PathpingOptions o, int parallelHops, PathpingElevationHandoff handoff)
        => new()
        {
            MaxHops = o.MaxHops,
            ProbesPerHop = o.ProbesPerHop,
            ParallelHops = parallelHops,
            Timeout = o.Timeout,
            BufferSize = o.BufferSize,
            PreferUdp = o.PreferUdp,
            Protocol = o.Protocol,
            ResolveNames = o.ResolveNames,
            TcpPort = o.TcpPort,
            InterfaceIndex = o.InterfaceIndex,
            SourceAddress = o.SourceAddress,
            Family = o.Family,
            OnHop = o.OnWalkHop,
            PathpingHandoff = handoff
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
