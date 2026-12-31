namespace Vestigium.Helpers.Network;

public sealed class PathpingOptions
{
    public const int DefaultMaxHops = IcmpTraceOptions.DefaultMaxHops;
    public const int DefaultProbesPerHop = IcmpTraceOptions.DefaultProbesPerHop;
    public const int DefaultSamplesPerHop = 10;
    public const int MinSamplesPerHop = 1;
    public const int MaxSamplesPerHop = 100;
    public const int DefaultParallelHops = 10;
    public const int MinParallelHops = 1;
    public const int MaxParallelHops = 30;

    public int MaxHops { get; set; } = DefaultMaxHops;
    public int ProbesPerHop { get; set; } = DefaultProbesPerHop;
    public int SamplesPerHop { get; set; } = DefaultSamplesPerHop;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(4);
    public TimeSpan SampleInterval { get; set; } = TimeSpan.FromMilliseconds(200);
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

public sealed record PathpingHop(
    int Ttl,
    string? Address,
    int Samples,
    int Received,
    int Lost,
    double HopLossPercent,
    double LinkLossPercent,
    long? MinMs,
    long? MaxMs,
    double? AverageMs,
    string? Name = null);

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
}
