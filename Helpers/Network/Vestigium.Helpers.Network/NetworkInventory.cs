using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Vestigium.Helpers.Network;

/// <summary>
/// NetBIOS over TCP/IP state of one adapter.
/// On Windows the reader returns the effective state: primarily <c>IP_ADAPTER_NETBIOS_OVER_TCPIP_ENABLED</c>,
/// otherwise the registry NetBIOS options. <see cref="Default"/> is retained for compatibility and is no longer returned by the Windows reader.
/// </summary>
public enum NetbiosOverTcp
{
    Unknown = 0,
    Disabled = 1,
    Enabled = 2,
    Default = 3
}

public sealed record UnicastAddress(
    AddressFamily Family,
    string Address,
    int PrefixLength,
    string? SubnetMask,
    bool IsDhcpAssigned);

/// <summary>DHCP state of one adapter.</summary>
/// <param name="IsEnabled">Whether DHCP is enabled, or <c>null</c> when unknown.</param>
/// <param name="Server">
/// The DHCP server, or <c>null</c> when unknown.
/// On Windows the .NET DHCP server is used first. If it is missing and DHCP is not disabled, the <c>GetAdaptersAddresses</c> <c>Dhcpv4Server</c> is used.
/// If that is also missing, the registry <c>DhcpServer</c> is used only when the interface is up, <c>EnableDHCP</c> is 1,
/// and <c>DhcpIPAddress</c> is a current IPv4 unicast address outside 169.254.0.0/16. The gateway and DNS servers are never substituted.
/// </param>
/// <param name="LeaseObtained">
/// The start of the current DHCP lease period. On Windows this is the registry <c>LeaseObtainedTime</c>:
/// the last renewal, or the initial grant if the lease has not been renewed. It equals <see cref="LeaseRenewed"/>.
/// It is retained for compatibility and is not the first-acquisition time that <c>ipconfig /all</c> shows as "Lease Obtained".
/// </param>
/// <param name="LeaseExpires">When the current DHCP lease expires. On Windows this is the registry <c>LeaseTerminatesTime</c>.</param>
public sealed record DhcpInfo(
    bool? IsEnabled,
    string? Server,
    DateTimeOffset? LeaseObtained,
    DateTimeOffset? LeaseExpires)
{
    /// <summary>
    /// The start of the current DHCP lease period: the last renewal, or the initial grant if the lease has not been renewed.
    /// On Windows this is the registry <c>LeaseObtainedTime</c>, the same value as <see cref="LeaseObtained"/>.
    /// On Linux and macOS it is the same lease-start value as <see cref="LeaseObtained"/>. <c>null</c> when unknown.
    /// </summary>
    public DateTimeOffset? LeaseRenewed { get; init; }
}

public sealed record AdapterDriver(
    string? Provider,
    string? Version,
    DateTimeOffset? Date,
    string? Description,
    string? Inf,
    string? HardwareId,
    string? Service);

/// <summary>
/// Local inventory row. <see cref="Mtu"/> is the interface MTU from the stack when it exposes one.
/// Remote frame size is <see cref="PathMtuResult.LargestPayload"/>, not this field.
/// <see cref="SpeedBitsPerSecond"/> is the link speed in bits per second, or <c>null</c> when the speed is unknown or cannot be read.
/// </summary>
public sealed record NetworkAdapter(
    string Id,
    string Name,
    string Description,
    NetworkInterfaceType Type,
    OperationalStatus Status,
    string? MacAddress,
    long? SpeedBitsPerSecond,
    bool SupportsMulticast,
    IReadOnlyList<UnicastAddress> UnicastAddresses,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers,
    DhcpInfo Dhcp,
    NetbiosOverTcp NetbiosOverTcp,
    int? InterfaceIndex,
    int? Ipv4Metric,
    bool? Ipv4MetricIsAutomatic,
    bool? Ipv4AutoconfigEnabled,
    int? Mtu,
    string? DnsSuffix,
    IReadOnlyList<string> WinsServers,
    bool? DnsRegistrationEnabled,
    bool? PhysicalAdapter,
    AdapterDriver? Driver,
    bool SupportsIpv4,
    bool SupportsIpv6)
{
    /// <summary>
    /// The connection-specific DNS suffix search list of this adapter.
    /// On Windows, the adapter <c>SearchList</c> when set, otherwise its <c>DhcpDomainSearchList</c>. Empty when neither is set.
    /// </summary>
    public IReadOnlyList<string> DnsSuffixSearchList { get; init; } = [];

    public bool IpEnabled => SupportsIpv4 || SupportsIpv6;

    public bool HasIpv4Unicast =>
        UnicastAddresses.Any(u => u.Family == AddressFamily.InterNetwork);

    public bool HasIpv6Unicast =>
        UnicastAddresses.Any(u => u.Family == AddressFamily.InterNetworkV6);
}

public sealed record TcpipStackInfo(
    string? HostName,
    string? Domain,
    string? NvDomain,
    string? DhcpDomain,
    string? NameServer,
    IReadOnlyList<string> DhcpNameServers,
    bool? IpEnableRouter,
    bool? SyncDomainWithMembership);

public sealed record WorkstationNetwork(
    string HostName,
    string? DomainName,
    DateTimeOffset CapturedUtc,
    IReadOnlyList<NetworkAdapter> Adapters,
    IReadOnlyList<string> DnsSuffixSearchList,
    TcpipStackInfo? Stack)
{
    /// <summary>
    /// The NetBIOS node type in the words <c>ipconfig /all</c> uses: Broadcast, Peer-Peer, Mixed or Hybrid.
    /// <c>null</c> outside Windows or when unknown.
    /// </summary>
    public string? NodeType { get; init; }

    /// <summary>Whether the WINS proxy is enabled. <c>null</c> outside Windows or when unknown.</summary>
    public bool? WinsProxyEnabled { get; init; }
}

public sealed record NetworkAdapterQuery(
    string? Name = null,
    string? Id = null,
    bool IncludeDown = true,
    bool IpEnabledOnly = false)
{
    /// <summary>
    /// When <c>true</c>, return the adapters that Windows <c>ipconfig /all</c> lists.
    /// On Windows this excludes loopback, NDIS filter interfaces, interfaces that are not bound to IP,
    /// inactive transition tunnels, WAN Miniport interfaces, the kernel debug network adapter and other hidden interfaces.
    /// Disconnected adapters stay. Default <c>false</c>, which keeps the full list, including loopback.
    /// On Linux and macOS the list is unchanged.
    /// </summary>
    public bool IpConfigView { get; init; }
}
