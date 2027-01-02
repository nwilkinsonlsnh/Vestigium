using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class IcmpEchoSeriesEngine
{
    internal const string MinIntervalMessage =
        "Interval must be at least 1 ms when Count is greater than 1 (at most 1,000 echoes per second).";

    private const int MaxPerSecond = 1000;
    private static readonly TimeSpan MaxDelayChunk = TimeSpan.FromDays(1);
    private static readonly long OneSecondStopwatchTicks = Stopwatch.Frequency;

    public static NetworkJob<IcmpEchoSeriesResult> Create(string target, IcmpEchoSeriesOptions? options)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var o = options ?? new IcmpEchoSeriesOptions();
        Guard(o);
        TraceResolve.GuardLiteral(host, o.Family);
        var jobId = "icmp-series-" + HelperLog.NewId();
        return new NetworkJob<IcmpEchoSeriesResult>(jobId, "icmpEchoSeries", (token, progress) =>
            RunAsync(jobId, host, o, token, progress, allowElevationForwarding: true));
    }

    internal static void Guard(IcmpEchoSeriesOptions o)
    {
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        TraceResolve.Guard(o.Family);

        if (o.Count is < 1 or > IcmpEchoSeriesOptions.MaxCount)
            throw new ArgumentOutOfRangeException(nameof(o.Count), $"Count must be between 1 and {IcmpEchoSeriesOptions.MaxCount}.");

        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");

        if (o.Interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.Interval), "Interval cannot be negative.");

        if (o.Count > 1 && o.Interval < IcmpEchoSeriesOptions.MinInterval)
            throw new ArgumentOutOfRangeException(nameof(o.Interval), MinIntervalMessage);

        var maxSpanTicks = (Int128)o.Interval.Ticks * (o.Count - 1);
        if (maxSpanTicks > IcmpEchoOptions.MaxJobDuration.Ticks)
            throw new ArgumentOutOfRangeException(nameof(o.Interval), "The scheduled series span cannot exceed 24 hours.");

        if (o.BufferSize is < IcmpEchoOptions.MinBufferSize or > IcmpEchoOptions.MaxBufferSize)
            throw new ArgumentOutOfRangeException(nameof(o.BufferSize), "BufferSize must be between 1 and 65500.");

        if (o.Ttl is < 1 or > 255)
            throw new ArgumentOutOfRangeException(nameof(o.Ttl), "Ttl must be between 1 and 255.");

        if (o.MaxDuration is { } md && (md <= TimeSpan.Zero || md > IcmpEchoOptions.MaxJobDuration))
            throw new ArgumentOutOfRangeException(nameof(o.MaxDuration), "MaxDuration must be greater than 0 and at most 24 hours.");
    }

    internal static async Task<IcmpEchoSeriesResult> RunAsync(
        string jobId,
        string target,
        IcmpEchoSeriesOptions rawOptions,
        CancellationToken token,
        IProgress<NetworkProgress>? progress,
        bool allowElevationForwarding = true)
    {
        var options = rawOptions.Clone();
        Guard(options);
        TraceResolve.GuardLiteral(target, options.Family);

        var totalClock = Stopwatch.StartNew();

        if (token.IsCancellationRequested)
        {
            return new IcmpEchoSeriesResult(
                jobId, target, null, NetworkJobStatus.Cancelled,
                0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
            {
                SendSpan = null,
                EchoElapsed = TimeSpan.Zero,
                TotalElapsed = totalClock.Elapsed
            };
        }

        using var boundedCts = options.MaxDuration is { } maxDur
            ? CancellationTokenSource.CreateLinkedTokenSource(token)
            : null;
        if (boundedCts is not null && options.MaxDuration is { } md)
            boundedCts.CancelAfter(md);

        var runToken = boundedCts?.Token ?? token;
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);

        IPAddress resolved;
        try
        {
            resolved = await IcmpTransportFactory.ResolveTargetAsync(target, options.Family, options.SourceAddress, workCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var stopStatus = token.IsCancellationRequested ? NetworkJobStatus.Cancelled : NetworkJobStatus.TimedOut;
            return new IcmpEchoSeriesResult(
                jobId, target, null, stopStatus,
                0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
            {
                SendSpan = null,
                EchoElapsed = TimeSpan.Zero,
                TotalElapsed = totalClock.Elapsed
            };
        }
        catch (Exception ex)
        {
            return new IcmpEchoSeriesResult(
                jobId, target, null, NetworkJobStatus.Failed,
                0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
            {
                SendSpan = null,
                EchoElapsed = TimeSpan.Zero,
                TotalElapsed = totalClock.Elapsed,
                Error = ex.Message
            };
        }

        var transport = IcmpTransportFactory.Current;
        var accessError = transport.CheckAccess(resolved.AddressFamily);
        if (accessError is not null)
        {
            if (allowElevationForwarding && NetworkElevation.Route(NetworkOperation.IcmpEchoSeries, supportedInProcess: true) == ElevationRoute.UseProvider)
            {
                return await RunElevatedAsync(jobId, target, options, totalClock, token, runToken, progress).ConfigureAwait(false);
            }

            return new IcmpEchoSeriesResult(
                jobId, target, resolved.ToString(), NetworkJobStatus.Failed,
                0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
            {
                SendSpan = null,
                EchoElapsed = TimeSpan.Zero,
                TotalElapsed = totalClock.Elapsed,
                NeedsElevation = true,
                Error = accessError
            };
        }

        var resolvedText = resolved.ToString();
        var payload = new byte[options.BufferSize];
        Array.Fill(payload, (byte)'v');
        var timeoutMs = Math.Clamp((int)Math.Ceiling(options.Timeout.TotalMilliseconds), IcmpEchoOptions.MinTimeoutMs, IcmpEchoOptions.MaxTimeoutMs);

        Channel<IcmpEchoSeriesEntry>? callbackChannel = null;
        Task? callbackTask = null;
        Exception? callbackException = null;
        var anyCallbackDelivered = 0;

        if (options.OnEcho is { } onEcho)
        {
            callbackChannel = Channel.CreateUnbounded<IcmpEchoSeriesEntry>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            callbackTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var item in callbackChannel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                    {
                        Interlocked.Exchange(ref anyCallbackDelivered, 1);
                        onEcho(item);
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref callbackException, ex, null);
                    try { workCts.Cancel(); } catch (ObjectDisposedException) { }
                }
            });
        }

        var completedBySeq = new ConcurrentDictionary<int, IcmpEchoSeriesEntry>();
        var sendGate = new SemaphoreSlim(1, 1);
        var recentSendTimestamps = new Queue<long>(MaxPerSecond);
        var timingLock = new object();
        long? firstSentTs = null;
        long? lastSentTs = null;
        long? latestFinishTs = null;
        var sentCount = 0;
        var interruptedCount = 0;
        var payloadRestricted = 0;
        var needsElevation = 0;
        var forwardOnFirstForbidden = 0;
        string? firstError = null;
        var resolveEachFailed = 0;

        void RecordSendTimestamp(long ts)
        {
            lock (timingLock)
            {
                if (firstSentTs is null || ts < firstSentTs.Value)
                    firstSentTs = ts;
                if (lastSentTs is null || ts > lastSentTs.Value)
                    lastSentTs = ts;
                if (latestFinishTs is null || ts > latestFinishTs.Value)
                    latestFinishTs = ts;
            }
        }

        void RecordFinishTimestamp(long ts)
        {
            lock (timingLock)
            {
                if (latestFinishTs is null || ts > latestFinishTs.Value)
                    latestFinishTs = ts;
            }
        }

        var scheduleClock = Stopwatch.StartNew();
        var echoTasks = new List<Task>(options.Count);

        async Task<long?> AcquireSendSlotAsync(CancellationToken ct)
        {
            await sendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                while (recentSendTimestamps.Count >= MaxPerSecond)
                {
                    var earliest = recentSendTimestamps.Peek();
                    var now = Stopwatch.GetTimestamp();
                    var elapsedTicks = now - earliest;
                    if (elapsedTicks >= OneSecondStopwatchTicks)
                    {
                        recentSendTimestamps.Dequeue();
                        continue;
                    }

                    var waitTicks = OneSecondStopwatchTicks - elapsedTicks;
                    var waitSpan = TimeSpan.FromTicks((long)((Int128)waitTicks * TimeSpan.TicksPerSecond / Stopwatch.Frequency) + 1);
                    if (waitSpan < TimeSpan.FromMilliseconds(1))
                        waitSpan = TimeSpan.FromMilliseconds(1);

                    sendGate.Release();
                    try
                    {
                        await Task.Delay(waitSpan, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await sendGate.WaitAsync(ct).ConfigureAwait(false);
                    }
                }

                if (ct.IsCancellationRequested)
                    return null;

                var ts = Stopwatch.GetTimestamp();
                recentSendTimestamps.Enqueue(ts);
                NetworkTestHooks.EchoSeriesSendSlot?.Invoke(ts);
                return ts;
            }
            finally
            {
                sendGate.Release();
            }
        }

        async Task RunOneEchoAsync(int sequence, IPAddress destIp)
        {
            long? acquiredTs;
            try
            {
                acquiredTs = await AcquireSendSlotAsync(workCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (acquiredTs is null)
                return;

            var sentOffsetMs = Math.Round(scheduleClock.Elapsed.TotalMilliseconds, 3);
            RecordSendTimestamp(acquiredTs.Value);
            Interlocked.Increment(ref sentCount);

            var req = new IcmpProbeRequest(
                destIp,
                payload,
                timeoutMs,
                options.Ttl,
                options.DontFragment,
                options.InterfaceIndex,
                options.SourceAddress,
                sequence);

            try
            {
                var reply = await transport.SendSampleAsync(req, workCts.Token).ConfigureAwait(false);
                if (reply.PayloadRestricted)
                    Interlocked.Exchange(ref payloadRestricted, 1);

                if (reply.Status == IcmpEchoStatus.ProtocolForbidden)
                {
                    if (sequence == 1
                        && allowElevationForwarding
                        && Volatile.Read(ref anyCallbackDelivered) == 0
                        && NetworkElevation.Route(NetworkOperation.IcmpEchoSeries, supportedInProcess: true) == ElevationRoute.UseProvider)
                    {
                        Interlocked.Exchange(ref forwardOnFirstForbidden, 1);
                        try { workCts.Cancel(); } catch (ObjectDisposedException) { }
                        return;
                    }

                    Interlocked.Exchange(ref needsElevation, 1);
                    if (!string.IsNullOrWhiteSpace(reply.Detail))
                        Interlocked.CompareExchange(ref firstError, reply.Detail, null);
                    try { workCts.Cancel(); } catch (ObjectDisposedException) { }
                }

                double? rtt = reply.Status == IcmpEchoStatus.Success ? Math.Round(reply.RoundtripMs, 2) : null;
                var entry = new IcmpEchoSeriesEntry(sequence, sentOffsetMs, rtt, reply.Status)
                {
                    Address = reply.Address ?? destIp.ToString(),
                    Ttl = reply.Ttl > 0 ? reply.Ttl : null
                };

                completedBySeq[sequence] = entry;
                callbackChannel?.Writer.TryWrite(entry);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref interruptedCount);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref firstError, ex.Message, null);
                var entry = new IcmpEchoSeriesEntry(sequence, sentOffsetMs, null, IcmpEchoStatus.Failed)
                {
                    Address = destIp.ToString()
                };
                completedBySeq[sequence] = entry;
                callbackChannel?.Writer.TryWrite(entry);
            }
            finally
            {
                RecordFinishTimestamp(Stopwatch.GetTimestamp());
            }
        }

        async Task RunResolveEachEchoAsync(int sequence)
        {
            IPAddress destIp;
            try
            {
                destIp = await IcmpTransportFactory.ResolveTargetAsync(target, options.Family, options.SourceAddress, workCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref resolveEachFailed, 1);
                Interlocked.CompareExchange(ref firstError, ex.Message, null);
                try { workCts.Cancel(); } catch (ObjectDisposedException) { }
                return;
            }

            await RunOneEchoAsync(sequence, destIp).ConfigureAwait(false);
        }

        try
        {
            for (var i = 1; i <= options.Count; i++)
            {
                if (i > 1 && options.Interval > TimeSpan.Zero)
                {
                    var targetTicks = (Int128)options.Interval.Ticks * (i - 1);
                    while (true)
                    {
                        if (workCts.IsCancellationRequested)
                            break;
                        if (options.MaxDuration is { } lim && totalClock.Elapsed >= lim)
                            break;

                        var remainingTicks = targetTicks - scheduleClock.Elapsed.Ticks;
                        if (remainingTicks <= 0)
                            break;

                        var delay = remainingTicks > MaxDelayChunk.Ticks
                            ? MaxDelayChunk
                            : TimeSpan.FromTicks((long)remainingTicks);

                        try
                        {
                            await Task.Delay(delay, workCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }

                if (workCts.IsCancellationRequested)
                    break;
                if (options.MaxDuration is { } limit && totalClock.Elapsed >= limit)
                    break;

                var seq = i;
                if (options.ResolveEach)
                    echoTasks.Add(RunResolveEachEchoAsync(seq));
                else
                    echoTasks.Add(RunOneEchoAsync(seq, resolved));
            }

            if (echoTasks.Count > 0)
                await Task.WhenAll(echoTasks).ConfigureAwait(false);
        }
        finally
        {
            callbackChannel?.Writer.TryComplete();
            if (callbackTask is not null)
                await callbackTask.ConfigureAwait(false);
            sendGate.Dispose();
        }

        if (Volatile.Read(ref forwardOnFirstForbidden) == 1 && !token.IsCancellationRequested)
        {
            return await RunElevatedAsync(jobId, target, options, totalClock, token, runToken, progress).ConfigureAwait(false);
        }

        if (callbackException is not null)
            ExceptionDispatchInfo.Capture(callbackException).Throw();

        var ordered = completedBySeq.Values.OrderBy(e => e.Sequence).ToList();
        var received = ordered.Count(e => e.Status == IcmpEchoStatus.Success);
        var lost = ordered.Count - received;
        var sent = Volatile.Read(ref sentCount);
        var interrupted = Math.Max(0, sent - ordered.Count);

        TimeSpan? sendSpan;
        TimeSpan echoElapsed;
        lock (timingLock)
        {
            if (sent == 0 || firstSentTs is null || lastSentTs is null)
            {
                sendSpan = null;
                echoElapsed = TimeSpan.Zero;
            }
            else
            {
                sendSpan = sent == 1
                    ? TimeSpan.Zero
                    : Stopwatch.GetElapsedTime(firstSentTs.Value, lastSentTs.Value);
                var endTs = latestFinishTs ?? lastSentTs.Value;
                echoElapsed = endTs <= firstSentTs.Value
                    ? TimeSpan.Zero
                    : Stopwatch.GetElapsedTime(firstSentTs.Value, endTs);
            }
        }

        var maxDurationExpired = !token.IsCancellationRequested
            && options.MaxDuration is { } maxCheck
            && (runToken.IsCancellationRequested || totalClock.Elapsed >= maxCheck);

        var status = DecideStatus(
            cancelled: token.IsCancellationRequested,
            maxDurationExpired: maxDurationExpired,
            failed: Volatile.Read(ref needsElevation) == 1 || Volatile.Read(ref resolveEachFailed) == 1,
            sent: sent,
            received: received);

        var totalElapsed = totalClock.Elapsed;
        IcmpEchoEngine.LogFinished(status, $"icmpEchoSeries job={jobId} target={target} sent={sent} received={received} lost={lost}");

        return new IcmpEchoSeriesResult(
            jobId,
            target,
            resolvedText,
            status,
            sent,
            received,
            lost,
            ordered)
        {
            Interrupted = interrupted,
            SendSpan = sendSpan,
            EchoElapsed = echoElapsed,
            TotalElapsed = totalElapsed,
            PayloadRestricted = Volatile.Read(ref payloadRestricted) == 1,
            NeedsElevation = Volatile.Read(ref needsElevation) == 1,
            Error = firstError
        };
    }

    private static NetworkJobStatus DecideStatus(bool cancelled, bool maxDurationExpired, bool failed, int sent, int received)
    {
        if (cancelled) return NetworkJobStatus.Cancelled;
        if (maxDurationExpired) return NetworkJobStatus.TimedOut;
        if (failed) return NetworkJobStatus.Failed;
        if (received > 0) return NetworkJobStatus.Success;
        return sent > 0 ? NetworkJobStatus.TimedOut : NetworkJobStatus.Failed;
    }

    private static async Task<IcmpEchoSeriesResult> RunElevatedAsync(
        string jobId,
        string target,
        IcmpEchoSeriesOptions options,
        Stopwatch totalClock,
        CancellationToken token,
        CancellationToken runToken,
        IProgress<NetworkProgress>? progress)
    {
        long? maxDurationTicks = null;
        if (options.MaxDuration is { } limit)
        {
            var remaining = limit - totalClock.Elapsed;
            if (remaining < TimeSpan.FromMilliseconds(100))
            {
                return new IcmpEchoSeriesResult(
                    jobId, target, null, NetworkJobStatus.TimedOut,
                    0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
                {
                    SendSpan = null,
                    EchoElapsed = null,
                    TotalElapsed = totalClock.Elapsed,
                    NeedsElevation = true
                };
            }

            maxDurationTicks = remaining.Ticks;
        }

        var request = new IcmpEchoSeriesElevationRequest(
            target,
            options.Count,
            options.Interval.Ticks,
            options.Timeout.Ticks,
            options.BufferSize,
            options.Ttl,
            options.DontFragment,
            maxDurationTicks,
            options.InterfaceIndex,
            options.SourceAddress,
            options.Family,
            options.ResolveEach);

        using var callbackCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        Channel<IcmpEchoSeriesEntry>? callbackChannel = null;
        Task? callbackTask = null;
        Exception? callbackException = null;

        if (options.OnEcho is { } onEcho)
        {
            callbackChannel = Channel.CreateUnbounded<IcmpEchoSeriesEntry>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            callbackTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var entry in callbackChannel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                        onEcho(entry);
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref callbackException, ex, null);
                    try { callbackCts.Cancel(); } catch (ObjectDisposedException) { }
                }
            });
        }

        var receivedBySeq = new Dictionary<int, IcmpEchoSeriesEntry>();
        var deliveredSeqs = new HashSet<int>();
        var gate = new object();
        var closed = false;

        void OnProgress(object item)
        {
            lock (gate)
            {
                if (closed)
                    return;

                if (item is IcmpEchoSeriesProgress batch && batch.Echos is not null)
                {
                    foreach (var entry in batch.Echos)
                    {
                        receivedBySeq[entry.Sequence] = entry;
                        if (deliveredSeqs.Add(entry.Sequence))
                            callbackChannel?.Writer.TryWrite(entry);
                    }
                }
                else if (item is IcmpEchoSeriesEntry single)
                {
                    receivedBySeq[single.Sequence] = single;
                    if (deliveredSeqs.Add(single.Sequence))
                        callbackChannel?.Writer.TryWrite(single);
                }
            }
        }

        try
        {
            var result = await NetworkElevation.Current!.ExecuteAsync<IcmpEchoSeriesElevationRequest, IcmpEchoSeriesResult>(
                NetworkOperation.IcmpEchoSeries,
                request,
                OnProgress,
                callbackCts.Token).ConfigureAwait(false);

            lock (gate)
            {
                closed = true;
                foreach (var entry in result.Echos.OrderBy(e => e.Sequence))
                {
                    if (deliveredSeqs.Add(entry.Sequence))
                        callbackChannel?.Writer.TryWrite(entry);
                }
            }

            callbackChannel?.Writer.TryComplete();
            if (callbackTask is not null)
                await callbackTask.ConfigureAwait(false);

            if (callbackException is not null)
                ExceptionDispatchInfo.Capture(callbackException).Throw();

            return result with { JobId = jobId };
        }
        catch (Exception ex) when (ex.GetType().Name == "ElevationException"
            && string.Equals(ex.GetType().GetProperty("Code")?.GetValue(ex) as string, "UnknownOperation", StringComparison.Ordinal))
        {
            lock (gate) { closed = true; }
            callbackChannel?.Writer.TryComplete();
            if (callbackTask is not null)
                await callbackTask.ConfigureAwait(false);

            return new IcmpEchoSeriesResult(
                jobId, target, null, NetworkJobStatus.Failed,
                0, 0, 0, Array.Empty<IcmpEchoSeriesEntry>())
            {
                SendSpan = null,
                EchoElapsed = null,
                TotalElapsed = totalClock.Elapsed,
                NeedsElevation = true,
                Error = "The installed elevated helper does not support IcmpEchoSeries. Update Vestigium.Helpers.Network.Elevated to 1.4.0 or newer."
            };
        }
        catch (OperationCanceledException)
        {
            List<IcmpEchoSeriesEntry> partial;
            lock (gate)
            {
                closed = true;
                partial = receivedBySeq.Values.OrderBy(e => e.Sequence).ToList();
            }

            callbackChannel?.Writer.TryComplete();
            if (callbackTask is not null)
                await callbackTask.ConfigureAwait(false);

            if (callbackException is not null)
                ExceptionDispatchInfo.Capture(callbackException).Throw();

            var received = partial.Count(e => e.Status == IcmpEchoStatus.Success);
            var lost = partial.Count - received;
            TimeSpan? sendSpan = partial.Count == 0
                ? null
                : TimeSpan.FromMilliseconds(Math.Max(0, partial[^1].SentOffsetMs - partial[0].SentOffsetMs));
            var status = token.IsCancellationRequested ? NetworkJobStatus.Cancelled : NetworkJobStatus.TimedOut;

            return new IcmpEchoSeriesResult(
                jobId,
                target,
                null,
                status,
                partial.Count,
                received,
                lost,
                partial)
            {
                Interrupted = 0,
                SendSpan = sendSpan,
                EchoElapsed = null,
                TotalElapsed = totalClock.Elapsed,
                NeedsElevation = true
            };
        }
    }
}
