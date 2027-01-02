using System.Text.Json.Serialization;

namespace Vestigium.Helpers.Network;

public sealed class PathpingOptions
{
    public const int DefaultMaxHops = IcmpTraceOptions.DefaultMaxHops;
    public const int DefaultProbesPerHop = IcmpTraceOptions.DefaultProbesPerHop;
    public const int DefaultSamplesPerHop = 100;
    public const int MinSamplesPerHop = 1;
    public const int MaxSamplesPerHop = 1000;
    public const int DefaultParallelHops = 10;
    public const int MinParallelHops = 1;
    public const int MaxParallelHops = 30;
    public static TimeSpan MinSampleInterval => TimeSpan.FromMilliseconds(1);

    public int MaxHops { get; set; } = DefaultMaxHops;
    public int ProbesPerHop { get; set; } = DefaultProbesPerHop;
    public int SamplesPerHop { get; set; } = DefaultSamplesPerHop;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(4);
    public TimeSpan SampleInterval { get; set; } = TimeSpan.FromMilliseconds(10);
    public int BufferSize { get; set; } = IcmpEchoOptions.DefaultBufferSize;
    public bool PreferUdp { get; set; }
    public ProbeProtocol? Protocol { get; set; }
    public bool ResolveNames { get; set; } = true;
    public int TcpPort { get; set; } = IcmpTraceOptions.DefaultTcpPort;
    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public TimeSpan? MaxDuration { get; set; }
    public Action<PathpingHop>? OnHop { get; set; }
    public Action<IcmpTraceHop>? OnWalkHop { get; set; }
    internal Action<PathpingHop>? OnHopCompleted { get; set; }

    /// <summary>
    /// Number of hops discovered and sampled at the same time, from 1 to 30. The default is 10.
    /// Set 1 to discover and sample one hop at a time, as in 2.3.0.
    /// </summary>
    public int ParallelHops { get; set; } = DefaultParallelHops;
}

public enum PathpingSampleStatus
{
    Success,
    TimedOut,
    DestinationUnreachable,
    ProtocolForbidden,
    Failed
}

public sealed record PathpingSample(
    int Sequence,
    double SentOffsetMs,
    double? RoundtripMs,
    PathpingSampleStatus Status)
{
    [JsonIgnore]
    public bool Lost => Status != PathpingSampleStatus.Success;

    /// <summary>Time from the start of the path ping run until this sample received a reply, timed out or failed.</summary>
    public double? CompletedOffsetMs { get; init; }
}

/// <summary>Final reachability status of a path ping hop.</summary>
public enum PathpingHopStatus
{
    /// <summary>Final status has not been computed yet (for example in live progress callbacks).</summary>
    Unknown,
    /// <summary>The hop answered at least one direct sample.</summary>
    Responding,
    /// <summary>The hop did not answer direct samples, while a later hop answered (the hop passes traffic).</summary>
    NoDirectReply,
    /// <summary>The hop did not answer direct samples and no later hop answered.</summary>
    NoReply
}

/// <summary>
/// Per-hop path ping measurements.
/// <paramref name="LinkLossPercent"/> is <c>null</c> when link loss cannot be computed
/// (for example on the last answering hop, on hops that do not answer direct probes, or in live callbacks before finalization).
/// </summary>
public sealed record PathpingHop(
    int Ttl,
    string? Address,
    int Samples,
    int Received,
    int Lost,
    double HopLossPercent,
    double? LinkLossPercent,
    long? MinMs,
    long? MaxMs,
    double? AverageMs,
    string? Name = null)
{
    private readonly IReadOnlyList<PathpingSample> _sampleDetails = Array.Empty<PathpingSample>();

    /// <summary>Ordered per-sample details for samples sent to this hop.</summary>
    public IReadOnlyList<PathpingSample> SampleDetails
    {
        get => _sampleDetails;
        init => _sampleDetails = value is null ? Array.Empty<PathpingSample>() : Array.AsReadOnly(value.ToArray());
    }

    /// <summary>Final hop status, or <see cref="PathpingHopStatus.Unknown"/> before finalization.</summary>
    public PathpingHopStatus Status { get; init; } = PathpingHopStatus.Unknown;

    /// <summary><c>true</c> when this answering hop has partial loss and the next answering hop has lower loss.</summary>
    public bool? RateLimitSuspected { get; init; }

    /// <summary>Time between sending the first and last sample for this hop, or <c>null</c> if no samples were sent.</summary>
    [JsonIgnore]
    public TimeSpan? SampleSpan => SampleDetails.Count == 0
        ? null
        : TimeSpan.FromMilliseconds(SampleDetails[^1].SentOffsetMs - SampleDetails[0].SentOffsetMs);

    /// <summary>Time from the start of this hop's first discovery probe until its last discovery probe finished. Does not include the name lookup.</summary>
    public TimeSpan? DiscoveryElapsed { get; init; }

    /// <summary>Time spent looking up this hop's name, or <c>null</c> when no lookup was started.</summary>
    public TimeSpan? LookupElapsed { get; init; }

    /// <summary>Time from the start of the path ping run until this hop's first sample was sent, or <c>null</c> when no sample was sent.</summary>
    public TimeSpan? SamplingStarted { get; init; }

    /// <summary>Time from this hop's first sample until its last sample finished, or <c>null</c> when no sample was sent.</summary>
    public TimeSpan? SamplingElapsed { get; init; }
}

public sealed record PathpingResult(
    string JobId,
    string Target,
    string? ResolvedAddress,
    NetworkJobStatus Status,
    bool Reached,
    ProbeProtocol ProbeProtocol,
    IcmpTraceResult Walk,
    IReadOnlyList<PathpingHop> Hops)
{
    public bool NeedsElevation { get; init; }
    public TimeSpan? DiscoveryElapsed { get; init; }
    public TimeSpan? SamplingElapsed { get; init; }
    public TimeSpan? TotalElapsed { get; init; }
}
