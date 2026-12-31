using System.Text.Json.Serialization;

namespace Vestigium.Helpers.Network;

public sealed class IcmpEchoSeriesOptions
{
    public const int DefaultCount = 100;
    public const int MaxCount = 10_000;
    public static TimeSpan MinInterval => TimeSpan.FromMilliseconds(1);

    public int Count { get; set; } = DefaultCount;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(10);
    public TimeSpan Timeout { get; set; } = IcmpEchoOptions.DefaultTimeout;
    public int BufferSize { get; set; } = IcmpEchoOptions.DefaultBufferSize;
    public int Ttl { get; set; } = 128;
    public bool DontFragment { get; set; }
    public TimeSpan? MaxDuration { get; set; }
    public int InterfaceIndex { get; set; }
    public string? SourceAddress { get; set; }
    public RouteFamily Family { get; set; } = RouteFamily.All;
    public bool ResolveEach { get; set; }
    public Action<IcmpEchoSeriesEntry>? OnEcho { get; set; }

    internal IcmpEchoSeriesOptions Clone() => new()
    {
        Count = Count,
        Interval = Interval,
        Timeout = Timeout,
        BufferSize = BufferSize,
        Ttl = Ttl,
        DontFragment = DontFragment,
        MaxDuration = MaxDuration,
        InterfaceIndex = InterfaceIndex,
        SourceAddress = SourceAddress,
        Family = Family,
        ResolveEach = ResolveEach,
        OnEcho = OnEcho
    };
}

public sealed record IcmpEchoSeriesEntry(
    int Sequence,
    double SentOffsetMs,
    double? RoundtripMs,
    IcmpEchoStatus Status)
{
    public string? Address { get; init; }
    public int? Ttl { get; init; }

    [JsonIgnore]
    public bool Lost => Status != IcmpEchoStatus.Success;
}

public sealed record IcmpEchoSeriesResult(
    string JobId,
    string Target,
    string? ResolvedAddress,
    NetworkJobStatus Status,
    int Sent,
    int Received,
    int Lost,
    IReadOnlyList<IcmpEchoSeriesEntry> Echos)
{
    private readonly IReadOnlyList<IcmpEchoSeriesEntry> _echos =
        Echos is null ? Array.Empty<IcmpEchoSeriesEntry>() : Array.AsReadOnly(Echos.ToArray());

    public IReadOnlyList<IcmpEchoSeriesEntry> Echos
    {
        get => _echos;
        init => _echos = value is null ? Array.Empty<IcmpEchoSeriesEntry>() : Array.AsReadOnly(value.ToArray());
    }

    public int Interrupted { get; init; }
    public TimeSpan? SendSpan { get; init; }
    public TimeSpan? EchoElapsed { get; init; }
    public TimeSpan TotalElapsed { get; init; }
    public bool PayloadRestricted { get; init; }
    public bool NeedsElevation { get; init; }
    public string? Error { get; init; }
}
