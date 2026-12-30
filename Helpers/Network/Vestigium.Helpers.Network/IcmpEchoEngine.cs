using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class IcmpEchoEngine
{
    public static NetworkJob<IcmpEchoResult> Create(string target, IcmpEchoOptions? options)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var o = options ?? new IcmpEchoOptions();
        Guard(o);
        var jobId = "icmp-" + HelperLog.NewId();
        return new NetworkJob<IcmpEchoResult>(jobId, "icmpEcho", async (token, progress) =>
        {
            var result = await RunAsync(jobId, host, o, token, progress).ConfigureAwait(false);
            IcmpEchoStats.WriteIfRequested(o.StatsPath, result);
            return result;
        });
    }

    private static void Guard(IcmpEchoOptions o)
    {
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        if (o.Count < 0)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"Count={o.Count} is below 0");
            throw new ArgumentOutOfRangeException(nameof(o.Count), "Count must be 0 (continuous) or at least 1.");
        }

        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"TimeoutMs={timeoutMs:0}");
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        }

        if (o.Interval < TimeSpan.Zero)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), "Interval is negative");
            throw new ArgumentOutOfRangeException(nameof(o.Interval), "Interval cannot be negative.");
        }

        if (o.BufferSize is < IcmpEchoOptions.MinBufferSize or > IcmpEchoOptions.MaxBufferSize)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"BufferSize={o.BufferSize}");
            throw new ArgumentOutOfRangeException(nameof(o.BufferSize), "BufferSize must be between 1 and 65500.");
        }

        if (o.Ttl is < 1 or > 255)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"Ttl={o.Ttl}");
            throw new ArgumentOutOfRangeException(nameof(o.Ttl), $"Ttl={o.Ttl}");
        }

        if (o.MaxDuration is { } explicitDuration
            && (explicitDuration <= TimeSpan.Zero || explicitDuration > IcmpEchoOptions.MaxJobDuration))
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"MaxDuration={explicitDuration}");
            throw new ArgumentOutOfRangeException(nameof(o.MaxDuration), "MaxDuration must be greater than 0 and at most 24 hours.");
        }

        if (o.Count != 0)
            return;

        o.MaxDuration ??= IcmpEchoOptions.DefaultContinuousDuration;
        var duration = o.MaxDuration.Value;

        if (duration > IcmpEchoOptions.ShortContinuousLimit)
        {
            if (o.AllowBurst)
            {
                HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), "burst past one minute");
                throw new ArgumentException("AllowBurst is limited to continuous jobs of one minute or less.", nameof(o.AllowBurst));
            }

            if (o.Interval >= IcmpEchoOptions.MinLongContinuousInterval) return;
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), "long interval below 1s");
            throw new ArgumentOutOfRangeException(
                nameof(o.Interval),
                "Continuous jobs longer than one minute require an Interval of at least 1 second.");
        }

        if (o.AllowBurst || o.Interval >= IcmpEchoOptions.MinContinuousInterval)
            return;

        HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), "continuous interval below 200ms");
        throw new ArgumentOutOfRangeException(
            nameof(o.Interval),
            "Continuous jobs require an Interval of at least 200 ms unless AllowBurst is set.");
    }

    internal static async Task<IcmpEchoResult> RunAsync(
        string jobId,
        string target,
        IcmpEchoOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        var replies = new List<IcmpEchoReply>();
        var buffer = new byte[options.BufferSize];
        Array.Fill(buffer, (byte)'v');

        IPAddress resolved;
        try
        {
            resolved = await IcmpTransportFactory.ResolveTargetAsync(target, options.Family, options.SourceAddress, token).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            return new IcmpEchoResult(
                jobId, target, null, NetworkJobStatus.Failed,
                0, 0, 0, 0, null, null, null, false,
                [new IcmpEchoReply(1, IcmpEchoStatus.Failed, null, 0, 0, false, ex.Message)]);
        }

        var resolvedText = resolved.ToString();
        var transport = IcmpTransportFactory.Current;
        var started = Stopwatch.StartNew();
        var sequence = 0;
        var status = NetworkJobStatus.Success;
        var payloadRestricted = false;
        var needsElevation = false;

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (options.Count > 0 && sequence >= options.Count)
                    break;
                if (options.MaxDuration is { } max && started.Elapsed >= max)
                    break;

                sequence++;
                var budget = (int)options.Timeout.TotalMilliseconds;
                if (options.MaxDuration is { } limit)
                {
                    var left = (int)(limit - started.Elapsed).TotalMilliseconds;
                    if (left <= 0)
                    {
                        sequence--;
                        break;
                    }

                    budget = Math.Min(budget, Math.Max(10, left));
                }

                var req = new IcmpProbeRequest(
                    resolved,
                    buffer,
                    budget,
                    options.Ttl,
                    options.DontFragment,
                    options.InterfaceIndex,
                    options.SourceAddress,
                    sequence);

                var probe = await transport.SendAsync(req, token).ConfigureAwait(false);
                if (probe.PayloadRestricted)
                    payloadRestricted = true;
                if (probe.NeedsElevation)
                    needsElevation = true;

                var reply = new IcmpEchoReply(
                    sequence,
                    probe.Status,
                    probe.Address ?? resolvedText,
                    probe.RoundtripTimeMs,
                    probe.Ttl,
                    probe.PayloadRestricted,
                    probe.Detail)
                {
                    NeedsElevation = probe.NeedsElevation
                };

                replies.Add(reply);
                progress?.Report(new NetworkProgress
                {
                    JobId = jobId,
                    Phase = "Running",
                    Sent = sequence,
                    Received = replies.Count(r => r.Status == IcmpEchoStatus.Success),
                    Sequence = sequence,
                    LastStatus = reply.Status.ToString(),
                    LastRoundtripMs = reply.RoundtripTimeMs
                });

                if (probe.Status == IcmpEchoStatus.ProtocolForbidden)
                {
                    var route = NetworkElevation.Route(NetworkOperation.IcmpEcho, supportedInProcess: true);
                    if (route == ElevationRoute.UseProvider && sequence == 1)
                    {
                        var elevReq = new IcmpEchoElevationRequest(
                            target,
                            options.Count,
                            (int)options.Timeout.TotalMilliseconds,
                            (int)options.Interval.TotalMilliseconds,
                            options.BufferSize,
                            options.Ttl,
                            options.DontFragment,
                            options.MaxDuration.HasValue ? (int)options.MaxDuration.Value.TotalMilliseconds : null,
                            options.AllowBurst,
                            options.InterfaceIndex,
                            options.SourceAddress,
                            options.Family);
                        return await NetworkElevation.Current!.ExecuteAsync<IcmpEchoElevationRequest, IcmpEchoResult>(
                            NetworkOperation.IcmpEcho, elevReq, null, token).ConfigureAwait(false);
                    }
                    break;
                }

                if (options.Count > 0 && sequence >= options.Count)
                    break;
                if (options.MaxDuration is { } afterMax && started.Elapsed >= afterMax)
                    break;

                if (options.Interval > TimeSpan.Zero)
                {
                    var delay = options.Interval;
                    if (options.MaxDuration is { } remLimit)
                    {
                        var remaining = remLimit - started.Elapsed;
                        if (remaining <= TimeSpan.Zero)
                            break;
                        if (delay > remaining)
                            delay = remaining;
                    }

                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            status = NetworkJobStatus.Cancelled;
        }

        var sent = replies.Count;
        var ok = replies.Where(r => r.Status == IcmpEchoStatus.Success).ToList();
        var received = ok.Count;
        var lost = sent - received;
        var loss = sent == 0 ? 0 : Math.Round(lost * 100.0 / sent, 2);
        long? min = received > 0 ? ok.Min(r => r.RoundtripTimeMs) : null;
        long? maxMs = received > 0 ? ok.Max(r => r.RoundtripTimeMs) : null;
        double? avg = received > 0 ? Math.Round(ok.Average(r => r.RoundtripTimeMs), 2) : null;

        return new IcmpEchoResult(
            jobId,
            target,
            resolvedText,
            status,
            sent,
            received,
            lost,
            loss,
            min,
            maxMs,
            avg,
            payloadRestricted,
            replies)
        {
            NeedsElevation = needsElevation
        };
    }

internal static void LogFinished(NetworkJobStatus status, string line)
    {
        switch (status)
        {
            case NetworkJobStatus.Success:
                NetworkLog.Success(HelperLog.Subcategories.Icmp, line);
                break;
            case NetworkJobStatus.Cancelled:
                NetworkLog.Warning(HelperLog.Subcategories.Icmp, line);
                break;
            case NetworkJobStatus.Pending:
            case NetworkJobStatus.Running:
            case NetworkJobStatus.Failed:
            case NetworkJobStatus.TimedOut:
            default:
                NetworkLog.Failed(HelperLog.Subcategories.Icmp, line);
                break;
        }
    }

    internal static NetworkJobStatus DecideStatus(bool cancelled, int targetCount, int sent, int received, bool protocolForbidden = false)
    {
        if (cancelled) return NetworkJobStatus.Cancelled;
        if (protocolForbidden) return NetworkJobStatus.Failed;
        if (received > 0) return NetworkJobStatus.Success;
        return sent > 0 ? NetworkJobStatus.TimedOut : NetworkJobStatus.Failed;
    }

    internal static IcmpEchoStatus MapStatus(IPStatus status) => status switch
    {
        IPStatus.Success => IcmpEchoStatus.Success,
        IPStatus.TimedOut => IcmpEchoStatus.TimedOut,
        IPStatus.TimeExceeded or IPStatus.TtlExpired or IPStatus.TtlReassemblyTimeExceeded => IcmpEchoStatus.TtlExpired,
        IPStatus.DestinationNetworkUnreachable or IPStatus.DestinationHostUnreachable
            or IPStatus.DestinationProtocolUnreachable or IPStatus.DestinationPortUnreachable
            or IPStatus.DestinationUnreachable => IcmpEchoStatus.DestinationUnreachable,
        _ => IcmpEchoStatus.Failed
    };

    internal static string? MapAddress(IPAddress? address)
        => address is null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            ? null
            : address.ToString();

    internal static bool IsForbidden(Exception ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is PlatformNotSupportedException) return true;
            if (cur is SocketException se && se.SocketErrorCode is SocketError.AccessDenied or SocketError.ProtocolNotSupported)
                return true;
            var message = cur.Message;
            if (message.Contains("not permitted", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
