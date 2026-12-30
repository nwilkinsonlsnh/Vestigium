namespace Vestigium.Helpers.Network;

public enum PathMtuOutcome
{
    Passed,
    TooBig,
    Unknown
}

/// <summary>
/// Indicates where a <see cref="PathMtuOutcome.TooBig"/> refusal originated.
/// </summary>
public enum PathMtuTooBigOrigin
{
    /// <summary>The refusal origin could not be determined.</summary>
    Unknown,
    /// <summary>The packet was refused locally by this computer's network stack or adapter.</summary>
    Local,
    /// <summary>The packet was refused by a router along the network path.</summary>
    Path
}

public sealed class PathMtuOptions
{
    public const int DefaultIpv4MaxPayload = 1472;
    public const int DefaultIpv6MaxPayload = 1452;
    public static readonly TimeSpan DefaultMaxDuration = TimeSpan.FromSeconds(60);
    public const int DefaultMaxProbes = 64;

    private int? _maxPayload;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
    public int MinPayload { get; set; } = IcmpEchoOptions.MinBufferSize;

    public int MaxPayload
    {
        get => _maxPayload ?? DefaultIpv4MaxPayload;
        set => _maxPayload = value;
    }

    internal bool HasExplicitMaxPayload => _maxPayload.HasValue;

    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public TimeSpan MaxDuration { get; set; } = DefaultMaxDuration;
    public int MaxProbes { get; set; } = DefaultMaxProbes;

    /// <summary>
    /// When <c>true</c>, caps the effective maximum payload at the outgoing adapter's MTU minus IP/ICMP headers.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool LimitToAdapterMtu { get; set; }

    /// <summary>
    /// When <c>true</c>, probes the effective maximum payload first and stops immediately if it passes.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool StartWithMaxPayload { get; set; }
}

public sealed record PathMtuTry(
    int Payload,
    bool Passed,
    PathMtuOutcome Outcome,
    IcmpEchoStatus Status,
    long RoundtripTimeMs)
{
    public int Size { get; init; }

    /// <summary>
    /// Origin of a <see cref="PathMtuOutcome.TooBig"/> refusal, or <c>null</c> for other outcomes.
    /// On Windows, ambiguous 11009 replies use a heuristic based on responder address, adapter MTU, and elapsed time.
    /// </summary>
    public PathMtuTooBigOrigin? TooBigOrigin { get; init; }

    /// <summary>
    /// Actual responder address for a passed probe or received ICMP message, or <c>null</c> when nothing answered or this computer refused the packet.
    /// </summary>
    public string? ReplyAddress { get; init; }

    /// <summary>
    /// Transport detail and, when the Windows 11009 heuristic decided <see cref="TooBigOrigin"/>, the rule that decided it.
    /// </summary>
    public string? Detail { get; init; }
}

public sealed record PathMtuResult(
    string JobId,
    string Target,
    string? ResolvedAddress,
    NetworkJobStatus Status,
    int? LargestPayload,
    bool HitCeiling,
    IReadOnlyList<PathMtuTry> Tries)
{
    public int? Mtu { get; init; }
    public string? LimitReached { get; init; }
    public bool NeedsElevation { get; init; }

    /// <summary>
    /// Interface MTU of the outgoing adapter for the resolved destination's family, or <c>null</c> when unknown.
    /// </summary>
    public int? AdapterMtu { get; init; }

    /// <summary>
    /// Maximum payload before any adapter MTU cap was applied, or <c>null</c> when not reported.
    /// </summary>
    public int? RequestedMaxPayload { get; init; }

    /// <summary>
    /// Effective maximum payload used by the search, or <c>null</c> when not reported (for example from an older elevated helper).
    /// </summary>
    public int? EffectiveMaxPayload { get; init; }
}
