namespace Vestigium.Helpers.Network;

public enum PathMtuOutcome
{
    Passed,
    TooBig,
    Unknown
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
}

public sealed record PathMtuTry(
    int Payload,
    bool Passed,
    PathMtuOutcome Outcome,
    IcmpEchoStatus Status,
    long RoundtripTimeMs)
{
    public int Size { get; init; }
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
}
