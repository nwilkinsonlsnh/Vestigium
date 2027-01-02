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

/// <summary>
/// Which DHCP and DNS actions the operating system and its running services support.
/// The result does not depend on elevation or on an attached elevation provider.
/// </summary>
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
