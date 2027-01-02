using System.Net.NetworkInformation;

namespace Vestigium.Helpers.Network;

public sealed class AdapterWatchOptions
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromMilliseconds(10);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(1);

    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan? Interval { get; set; }
}

/// <summary><see cref="SpeedBitsPerSecond"/> is the link speed in bits per second, or <c>0</c> when the speed is unknown or cannot be read.</summary>
public sealed record AdapterWatchSample(
    DateTimeOffset At,
    OperationalStatus Status,
    long SpeedBitsPerSecond);

public sealed record AdapterWatchResult(
    string JobId,
    string AdapterName,
    string AdapterId,
    TimeSpan Elapsed,
    OperationalStatus FirstStatus,
    OperationalStatus LastStatus,
    IReadOnlyList<AdapterWatchSample> Samples);
