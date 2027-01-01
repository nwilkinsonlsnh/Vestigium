using System.Collections.Concurrent;
using System.Diagnostics;

namespace Vestigium.Helpers.Network;

public enum ProbeProtocol
{
    Icmp,
    Udp,
    Tcp
}

public sealed class IcmpTraceOptions
{
    public const int DefaultMaxHops = 30;
    public const int DefaultProbesPerHop = 3;
    public const int DefaultTcpPort = 80;

    public int MaxHops { get; set; } = DefaultMaxHops;
    public int ProbesPerHop { get; set; } = DefaultProbesPerHop;
    public int ParallelHops { get; set; } = 1;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(4);
    public int BufferSize { get; set; } = IcmpEchoOptions.DefaultBufferSize;
    public bool PreferUdp { get; set; }
    public ProbeProtocol? Protocol { get; set; }
    public bool SecondPass { get; set; }
    public int TcpPort { get; set; } = DefaultTcpPort;
    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public bool ResolveNames { get; set; } = true;
    public bool AllProbes { get; set; }
    public Action<IcmpTraceHop>? OnHop { get; set; }

    // Set only by PathpingEngine. When the initial Linux check finds ICMP refused,
    // the trace asks whether the whole path ping should run in the elevated helper.
    internal PathpingElevationHandoff? PathpingHandoff { get; set; }

    internal IcmpTraceOptions Clone() => new()
    {
        MaxHops = MaxHops,
        ProbesPerHop = ProbesPerHop,
        ParallelHops = ParallelHops,
        Timeout = Timeout,
        BufferSize = BufferSize,
        PreferUdp = PreferUdp,
        Protocol = Protocol,
        SecondPass = SecondPass,
        TcpPort = TcpPort,
        InterfaceIndex = InterfaceIndex,
        SourceAddress = SourceAddress,
        Family = Family,
        ResolveNames = ResolveNames,
        AllProbes = AllProbes,
        OnHop = OnHop,
        PathpingHandoff = PathpingHandoff
    };
}

public sealed record IcmpTraceProbe(
    int Ttl,
    int Probe,
    ProbeProtocol Protocol,
    IcmpEchoStatus Status,
    string? Address,
    long RoundtripTimeMs,
    string? Detail)
{
    public double RoundtripMs { get; init; }
}

public sealed record IcmpTraceHop(
    int Ttl,
    string? Address,
    IReadOnlyList<IcmpTraceProbe> Probes,
    string? Name = null);

public sealed record IcmpTraceResult(
    string JobId,
    string Target,
    string? ResolvedAddress,
    NetworkJobStatus Status,
    bool Reached,
    ProbeProtocol ProbeProtocol,
    int HopCount,
    IReadOnlyList<IcmpTraceHop> Hops)
{
    public bool NeedsElevation { get; init; }
    public bool ElevationSuggested { get; init; }
}

internal sealed class PathpingElevationHandoff
{
    public bool Required { get; set; }
    public Action<ProbeProtocol, System.Net.IPAddress>? OnProtocolSettled { get; set; }
    public Action<IcmpTraceHop, bool>? OnHopDiscovered { get; set; }

    /// <summary>Called as soon as the first discovery probe of a hop finds an address.</summary>
    public Action<IcmpTraceHop, bool>? OnHopAddressFound { get; set; }

    /// <summary>The path ping run clock, so hop timings share the run start.</summary>
    public Stopwatch? Clock { get; set; }

    /// <summary>Caller cancellation and the run time limit. Ends a name lookup wait promptly.</summary>
    public CancellationToken LookupCancellation { get; set; }

    /// <summary>Per-hop timing and name lookup state for this path ping run.</summary>
    public ConcurrentDictionary<int, PathpingHopTiming> HopTimings { get; } = new();
}
