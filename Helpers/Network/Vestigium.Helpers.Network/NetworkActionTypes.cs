namespace Vestigium.Helpers.Network;

public enum NetworkActionStatus
{
    Succeeded,
    NeedsElevation,
    NotSupported,
    NotApplicable,
    Failed
}

public sealed record NetworkActionResult(
    NetworkActionStatus Status,
    string? Adapter,
    string? Detail);

public sealed record DnsCacheEntry(
    string Name,
    string Type,
    int Ttl,
    string Data);

public sealed record DnsCacheResult(
    NetworkActionStatus Status,
    IReadOnlyList<DnsCacheEntry> Entries,
    string? Detail);

public sealed record NetworkActionSupport(
    bool ReleaseDhcp,
    bool RenewDhcp,
    bool FlushDnsCache,
    bool GetDnsCache,
    bool RegisterDns,
    string? ReleaseDhcpReason = null,
    string? RenewDhcpReason = null,
    string? FlushDnsCacheReason = null,
    string? GetDnsCacheReason = null,
    string? RegisterDnsReason = null);
