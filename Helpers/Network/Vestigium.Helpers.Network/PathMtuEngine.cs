using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class PathMtuEngine
{
    public const int Ipv4HeaderOverhead = 28;
    public const int Ipv6HeaderOverhead = 48;

    public static NetworkJob<PathMtuResult> Create(string target, PathMtuOptions? options)
    {
        var host = HelperGuard.NotBlank(target, nameof(target)).Trim();
        var o = options ?? new PathMtuOptions();
        Guard(o);
        EgressBind.Validate(o.InterfaceIndex, o.SourceAddress);
        var jobId = "pmtu-" + HelperLog.NewId();
        return new NetworkJob<PathMtuResult>(jobId, "pathMtu", (token, progress) => RunAsync(jobId, host, o, token, progress));
    }

    internal static void Guard(PathMtuOptions o)
    {
        if (o.MinPayload < IcmpEchoOptions.MinBufferSize || o.MinPayload > IcmpEchoOptions.MaxBufferSize)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"MinPayload={o.MinPayload}");
            throw new ArgumentOutOfRangeException(nameof(o.MinPayload), "MinPayload must be between 1 and 65500.");
        }

        if (o.MaxPayload < o.MinPayload || o.MaxPayload > IcmpEchoOptions.MaxBufferSize)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"MaxPayload={o.MaxPayload}");
            throw new ArgumentOutOfRangeException(nameof(o.MaxPayload), "MaxPayload must be between MinPayload and 65500.");
        }

        var timeoutMs = o.Timeout.TotalMilliseconds;
        if (timeoutMs is < IcmpEchoOptions.MinTimeoutMs or > IcmpEchoOptions.MaxTimeoutMs)
        {
            HelperLog.Reject(HelperLog.AppIds.Network, HelperLog.Subcategories.Icmp, nameof(Guard), $"TimeoutMs={timeoutMs:0}");
            throw new ArgumentOutOfRangeException(nameof(o.Timeout), "Timeout must be between 10 ms and 60 s.");
        }

        if (o.MaxDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(o.MaxDuration), "MaxDuration must be greater than zero.");

        if (o.MaxProbes < 1)
            throw new ArgumentOutOfRangeException(nameof(o.MaxProbes), "MaxProbes must be at least 1.");
    }

    internal static PathMtuOutcome Classify(IcmpEchoStatus status, string? detail)
        => Classify(status, detail, isTooBig: false, payloadRestricted: false);

    internal static PathMtuOutcome Classify(IcmpEchoStatus status, string? detail, bool isTooBig, bool payloadRestricted)
    {
        if (payloadRestricted)
            return PathMtuOutcome.Unknown;
        if (status == IcmpEchoStatus.Success)
            return PathMtuOutcome.Passed;
        if (isTooBig)
            return PathMtuOutcome.TooBig;
        if (detail is not null
            && (detail.Contains("PacketTooBig", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("NeedFrag", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("FragmentationNeeded", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("MessageTooLong", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("too big", StringComparison.OrdinalIgnoreCase)))
            return PathMtuOutcome.TooBig;
        return PathMtuOutcome.Unknown;
    }

    internal static void Step(PathMtuOutcome outcome, int mid, ref int lo, ref int hi, ref int? largest, HashSet<int> unknown)
    {
        switch (outcome)
        {
            case PathMtuOutcome.Passed:
                largest = mid;
                lo = mid + 1;
                break;
            case PathMtuOutcome.TooBig:
                hi = mid - 1;
                break;
            default:
                unknown.Add(mid);
                break;
        }
    }

    internal static int? NextSize(int lo, int hi, HashSet<int> unknown)
    {
        if (lo > hi)
            return null;
        var mid = lo + ((hi - lo) / 2);
        if (!unknown.Contains(mid))
            return mid;
        for (var size = lo; size <= hi; size++)
        {
            if (!unknown.Contains(size))
                return size;
        }

        return null;
    }

    internal static async Task<PathMtuResult> RunAsync(
        string jobId,
        string target,
        PathMtuOptions options,
        CancellationToken token,
        IProgress<NetworkProgress>? progress)
    {
        NetworkLog.Pending(HelperLog.Subcategories.Icmp, $"pathMtu job={jobId} target={target} min={options.MinPayload} max={options.MaxPayload}");
        IPAddress resolved;
        try
        {
            resolved = await IcmpTransportFactory.ResolveTargetAsync(target, options.Family, options.SourceAddress, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new PathMtuResult(jobId, target, null, NetworkJobStatus.Failed, null, false, []);
        }

        var overhead = resolved.AddressFamily == AddressFamily.InterNetworkV6 ? Ipv6HeaderOverhead : Ipv4HeaderOverhead;
        var maxPayload = options.HasExplicitMaxPayload
            ? options.MaxPayload
            : (resolved.AddressFamily == AddressFamily.InterNetworkV6 ? PathMtuOptions.DefaultIpv6MaxPayload : PathMtuOptions.DefaultIpv4MaxPayload);
        if (maxPayload < options.MinPayload)
            maxPayload = options.MinPayload;

        var tries = new List<PathMtuTry>();
        int? largest = null;
        var lo = options.MinPayload;
        var hi = maxPayload;
        var unknown = new HashSet<int>();
        var started = Stopwatch.StartNew();
        var status = NetworkJobStatus.Success;
        string? limitReached = null;
        var needsElevation = false;
        var seq = 0;

        try
        {
            // Verify MinPayload passes first (R-30: if smallest payload does not pass, search ends).
            var firstSize = lo;
            var checkingMin = true;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (started.Elapsed >= options.MaxDuration)
                {
                    limitReached = "MaxDuration";
                    break;
                }

                if (tries.Count >= options.MaxProbes)
                {
                    limitReached = "MaxProbes";
                    break;
                }

                int? next = checkingMin ? firstSize : NextSize(lo, hi, unknown);
                if (next is null)
                    break;

                var payloadSize = next.Value;
                seq++;
                var payload = new byte[payloadSize];
                Array.Fill(payload, (byte)'m');

                var remainingMs = (int)Math.Min(options.Timeout.TotalMilliseconds, Math.Max(10, (options.MaxDuration - started.Elapsed).TotalMilliseconds));
                var reply = await IcmpTransportFactory.Current.SendAsync(
                    new IcmpProbeRequest(resolved, payload, remainingMs, 128, true, options.InterfaceIndex, options.SourceAddress, seq),
                    token).ConfigureAwait(false);

                if (reply.NeedsElevation)
                    needsElevation = true;

                var outcome = Classify(reply.Status, reply.Detail, reply.IsTooBig, reply.PayloadRestricted);
                var passed = outcome == PathMtuOutcome.Passed;
                tries.Add(new PathMtuTry(payloadSize, passed, outcome, reply.Status, reply.RoundtripTimeMs)
                {
                    Size = payloadSize + overhead
                });

                progress?.Report(new NetworkProgress
                {
                    JobId = jobId,
                    Phase = "PathMtu",
                    Sequence = seq,
                    Sent = seq,
                    Received = passed ? 1 : 0,
                    LastStatus = outcome.ToString(),
                    LastRoundtripMs = reply.RoundtripTimeMs
                });

                if (reply.Status == IcmpEchoStatus.ProtocolForbidden)
                {
                    var route = NetworkElevation.Route(NetworkOperation.PathMtu, supportedInProcess: true);
                    if (route == ElevationRoute.UseProvider && tries.Count == 1)
                    {
                        var elevReq = new PathMtuElevationRequest(
                            target, (int)options.Timeout.TotalMilliseconds, options.MinPayload, options.MaxPayload,
                            options.HasExplicitMaxPayload, options.InterfaceIndex, options.SourceAddress,
                            options.Family, (int)options.MaxDuration.TotalMilliseconds, options.MaxProbes);
                        return await NetworkElevation.Current!.ExecuteAsync<PathMtuElevationRequest, PathMtuResult>(
                            NetworkOperation.PathMtu, elevReq, null, token).ConfigureAwait(false);
                    }
                    status = NetworkJobStatus.Failed;
                    break;
                }

                if (checkingMin)
                {
                    checkingMin = false;
                    if (!passed)
                        break; // Smallest payload did not pass (R-30).
                    largest = payloadSize;
                    lo = payloadSize + 1;
                    continue;
                }

                Step(outcome, payloadSize, ref lo, ref hi, ref largest, unknown);
            }
        }
        catch (OperationCanceledException)
        {
            status = NetworkJobStatus.Cancelled;
        }

        if (status == NetworkJobStatus.Success && largest is null && tries.Count > 0)
            status = NetworkJobStatus.Failed;

        var hitCeiling = largest.HasValue && largest.Value >= maxPayload;
        int? mtu = largest.HasValue ? largest.Value + overhead : null;

        var result = new PathMtuResult(
            jobId,
            target,
            resolved.ToString(),
            status,
            largest,
            hitCeiling,
            tries)
        {
            Mtu = mtu,
            LimitReached = limitReached,
            NeedsElevation = needsElevation
        };

        IcmpEchoEngine.LogFinished(status, $"pathMtu job={jobId} target={target} mtu={mtu} largest={largest} tries={tries.Count} limit={limitReached ?? "none"}");
        return result;
    }
}
