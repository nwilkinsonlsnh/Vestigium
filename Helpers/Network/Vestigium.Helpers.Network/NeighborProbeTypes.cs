namespace Vestigium.Helpers.Network;

public sealed class NeighborProbeOptions
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);
    public TimeSpan Timeout { get; set; } = DefaultTimeout;
}

public sealed record NeighborProbeResult(
    string Address,
    string? MacAddress,
    bool Found)
{
    public int? InterfaceIndex { get; init; }
    public string? InterfaceName { get; init; }
    public long ElapsedMs { get; init; }
    public bool NeedsElevation { get; init; }
}
