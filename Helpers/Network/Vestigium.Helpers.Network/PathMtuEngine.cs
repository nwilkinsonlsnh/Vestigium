using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Vestigium.Helpers;

namespace Vestigium.Helpers.Network;

internal static class PathMtuEngine
{
    public const int Ipv4HeaderOverhead = 28;
    public const int Ipv6HeaderOverhead = 48;
    internal const int MinElevatedDurationMs = 100;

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

    internal static bool IsDistinctReply(
        string? replyAddress,
        IPAddress destination,
        IReadOnlySet<IPAddress> localAddresses)
    {
        if (string.IsNullOrWhiteSpace(replyAddress))
            return false;
        if (!IPAddress.TryParse(replyAddress.Trim(), out var ip))
            return false;

        var norm = EgressLookup.NormalizeAddress(ip);
        if (norm.Equals(IPAddress.Any) || norm.Equals(IPAddress.IPv6Any))
            return false;
        if (norm.Equals(EgressLookup.NormalizeAddress(destination)))
            return false;
        if (localAddresses.Contains(norm))
            return false;

        return true;
    }

    internal static (PathMtuTooBigOrigin? Origin, string? ReplyAddress, string? Detail) ResolveTryMetadata(
        IcmpProbeReply reply,
        PathMtuOutcome outcome,
        int packetSize,
        int? adapterMtu,
        IPAddress destination,
        IReadOnlySet<IPAddress> localAddresses)
    {
        if (outcome != PathMtuOutcome.TooBig)
        {
            string? addr = outcome == PathMtuOutcome.Passed
                ? (reply.ReplyAddress ?? reply.Address)
                : (reply.Status is IcmpEchoStatus.DestinationUnreachable or IcmpEchoStatus.TtlExpired ? reply.ReplyAddress : null);
            return (null, addr, reply.Detail);
        }

        if (reply.WindowsTooBig != WindowsTooBigSource.None)
        {
            if (reply.WindowsTooBig == WindowsTooBigSource.ReplyStatus
                && IsDistinctReply(reply.ReplyAddress, destination, localAddresses))
            {
                return (
                    PathMtuTooBigOrigin.Path,
                    reply.ReplyAddress,
                    AppendDetail(reply.Detail, $"Path: distinct responder {reply.ReplyAddress}"));
            }

            if (adapterMtu is { } amtu && packetSize > amtu)
            {
                return (
                    PathMtuTooBigOrigin.Local,
                    null,
                    AppendDetail(reply.Detail, $"Local: size {packetSize} exceeds adapter MTU {amtu}"));
            }

            var elapsed = reply.MeasuredElapsedMs ?? reply.RoundtripMs;
            if (elapsed < 1.0)
            {
                return (
                    PathMtuTooBigOrigin.Local,
                    null,
                    AppendDetail(reply.Detail, string.Create(CultureInfo.InvariantCulture, $"Local: no distinct responder and elapsed {elapsed:0.##} ms < 1 ms")));
            }

            if (reply.WindowsTooBig == WindowsTooBigSource.Error)
            {
                return (
                    PathMtuTooBigOrigin.Local,
                    null,
                    AppendDetail(reply.Detail, "Local: Windows no-reply error 11009"));
            }

            return (
                PathMtuTooBigOrigin.Unknown,
                null,
                AppendDetail(reply.Detail, "Unknown: ambiguous Windows 11009 reply"));
        }

        var origin = reply.TooBigOrigin ?? PathMtuTooBigOrigin.Unknown;
        var replyAddr = origin == PathMtuTooBigOrigin.Local ? null : reply.ReplyAddress;
        return (origin, replyAddr, reply.Detail);
    }

    private static string AppendDetail(string? baseDetail, string note)
        => string.IsNullOrWhiteSpace(baseDetail) ? note : $"{baseDetail}; {note}";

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

        var started = Stopwatch.StartNew();
        var overhead = resolved.AddressFamily == AddressFamily.InterNetworkV6 ? Ipv6HeaderOverhead : Ipv4HeaderOverhead;
        var requestedMaxPayload = options.HasExplicitMaxPayload
            ? options.MaxPayload
            : (resolved.AddressFamily == AddressFamily.InterNetworkV6 ? PathMtuOptions.DefaultIpv6MaxPayload : PathMtuOptions.DefaultIpv4MaxPayload);
        if (requestedMaxPayload < options.MinPayload)
            requestedMaxPayload = options.MinPayload;

        var egress = EgressLookup.TryResolveForPathMtu(resolved, options.InterfaceIndex, options.SourceAddress, out var localAddresses);
        var adapterMtu = egress?.Mtu;
        var adapterMaxPayload = egress?.MaxPayload;

        var effectiveMaxPayload = requestedMaxPayload;
        if (options.LimitToAdapterMtu && adapterMaxPayload is { } cap)
        {
            if (cap < options.MinPayload)
            {
                var failed = new PathMtuResult(jobId, target, resolved.ToString(), NetworkJobStatus.Failed, null, false, [])
                {
                    Mtu = null,
                    AdapterMtu = adapterMtu,
                    RequestedMaxPayload = requestedMaxPayload,
                    EffectiveMaxPayload = cap
                };
                IcmpEchoEngine.LogFinished(NetworkJobStatus.Failed, $"pathMtu job={jobId} target={target} adapterMtu={adapterMtu} min={options.MinPayload} cap={cap} tries=0");
                return failed;
            }

            if (cap < effectiveMaxPayload)
                effectiveMaxPayload = cap;
        }

        var tries = new List<PathMtuTry>();
        int? largest = null;
        var lo = options.MinPayload;
        var hi = effectiveMaxPayload;
        var unknown = new HashSet<int>();
        var status = NetworkJobStatus.Success;
        string? limitReached = null;
        var needsElevation = false;
        var seq = 0;

        try
        {
            var checkingMaxFirst = options.StartWithMaxPayload;
            var checkingMin = !options.StartWithMaxPayload;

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

                int? next = checkingMaxFirst
                    ? effectiveMaxPayload
                    : checkingMin
                        ? options.MinPayload
                        : NextSize(lo, hi, unknown);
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
                var packetSize = payloadSize + overhead;
                var (tooBigOrigin, replyAddress, detail) = ResolveTryMetadata(reply, outcome, packetSize, adapterMtu, resolved, localAddresses);

                tries.Add(new PathMtuTry(payloadSize, passed, outcome, reply.Status, reply.RoundtripTimeMs)
                {
                    Size = packetSize,
                    TooBigOrigin = tooBigOrigin,
                    ReplyAddress = replyAddress,
                    Detail = detail
                });

                progress?.Report(new NetworkProgress
                {
                    JobId = jobId,
                    Phase = "Pmtu",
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
                        var remainingProbes = options.MaxProbes - tries.Count;
                        if (remainingProbes < 1)
                        {
                            limitReached = "MaxProbes";
                            status = NetworkJobStatus.Failed;
                            break;
                        }

                        var remainingDurationMs = (int)Math.Floor((options.MaxDuration - started.Elapsed).TotalMilliseconds);
                        if (remainingDurationMs < MinElevatedDurationMs)
                        {
                            limitReached = "MaxDuration";
                            status = NetworkJobStatus.Failed;
                            break;
                        }

                        var elevReq = new PathMtuElevationRequest(
                            target,
                            (int)options.Timeout.TotalMilliseconds,
                            options.MinPayload,
                            options.MaxPayload,
                            options.HasExplicitMaxPayload,
                            options.InterfaceIndex,
                            options.SourceAddress,
                            options.Family,
                            remainingDurationMs,
                            remainingProbes)
                        {
                            LimitToAdapterMtu = options.LimitToAdapterMtu,
                            StartWithMaxPayload = options.StartWithMaxPayload
                        };
                        return await NetworkElevation.Current!.ExecuteAsync<PathMtuElevationRequest, PathMtuResult>(
                            NetworkOperation.PathMtu, elevReq, null, token).ConfigureAwait(false);
                    }

                    status = NetworkJobStatus.Failed;
                    break;
                }

                if (checkingMaxFirst)
                {
                    checkingMaxFirst = false;
                    if (passed)
                    {
                        largest = payloadSize;
                        break;
                    }

                    if (effectiveMaxPayload == options.MinPayload)
                        break;

                    if (outcome == PathMtuOutcome.TooBig)
                    {
                        hi = payloadSize - 1;
                    }
                    else
                    {
                        unknown.Add(payloadSize);
                        hi = payloadSize - 1;
                    }

                    checkingMin = true;
                    continue;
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

        var hitCeiling = largest.HasValue && largest.Value >= effectiveMaxPayload;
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
            NeedsElevation = needsElevation,
            AdapterMtu = adapterMtu,
            RequestedMaxPayload = requestedMaxPayload,
            EffectiveMaxPayload = effectiveMaxPayload
        };

        IcmpEchoEngine.LogFinished(status, $"pathMtu job={jobId} target={target} mtu={mtu} largest={largest} adapterMtu={adapterMtu} tries={tries.Count} limit={limitReached ?? "none"}");
        return result;
    }
}
