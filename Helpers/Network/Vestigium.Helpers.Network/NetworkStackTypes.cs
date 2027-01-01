using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace Vestigium.Helpers.Network;

public enum TransportProtocol
{
    Tcp,
    Udp
}

public enum RouteFamily
{
    All,
    Pv4,
    Pv6
}

public sealed record NetworkConnectionQuery(
    TransportProtocol? Protocol = null,
    bool ListeningOnly = false,
    bool EstablishedOnly = false)
{
    public RouteFamily Family { get; init; } = RouteFamily.All;
    public int? Port { get; init; }
    public int? ProcessId { get; init; }
    public string? ProcessName { get; init; }
}

public enum ConnectionOwnerStatus
{
    Unspecified = 0,
    Identified = 1,
    NoOwner = 2,
    Hidden = 3,
    Unknown = 4
}

public sealed record NetworkConnection(
    TransportProtocol Protocol,
    AddressFamily Family,
    string LocalAddress,
    int LocalPort,
    string? RemoteAddress,
    int? RemotePort,
    string? State,
    int? ProcessId,
    string? ProcessName)
{
    public bool OwnerHidden { get; init; }
    public ConnectionOwnerStatus OwnerStatus { get; init; }

    [JsonIgnore]
    public TcpState? TcpConnectionState => Protocol == TransportProtocol.Tcp ? ParseTcpState(State) : null;

    private static TcpState ParseTcpState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return TcpState.Unknown;
        var trimmed = state.Trim();
        if (!char.IsAsciiLetter(trimmed[0]) || trimmed.IndexOf(',') >= 0)
            return TcpState.Unknown;
        return Enum.TryParse<TcpState>(trimmed, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : TcpState.Unknown;
    }
}

public sealed record TcpStatisticsSnapshot(
    long ConnectionsAccepted,
    long ConnectionsInitiated,
    long CumulativeConnections,
    long CurrentConnections,
    long FailedConnectionAttempts,
    long ResetConnections,
    long SegmentsReceived,
    long SegmentsSent,
    long ErrorsReceived)
{
    private readonly TcpStatisticsCounters? _nullableCounters;

    /// <summary>
    /// The TCP counters, with <c>null</c> for a counter the operating system did not provide.
    /// When this property was not set, it returns the values of the existing counters.
    /// </summary>
    public TcpStatisticsCounters NullableCounters
    {
        get => _nullableCounters ?? new TcpStatisticsCounters
        {
            ConnectionsAccepted = ConnectionsAccepted,
            ConnectionsInitiated = ConnectionsInitiated,
            CumulativeConnections = CumulativeConnections,
            CurrentConnections = CurrentConnections,
            FailedConnectionAttempts = FailedConnectionAttempts,
            ResetConnections = ResetConnections,
            SegmentsReceived = SegmentsReceived,
            SegmentsSent = SegmentsSent,
            ErrorsReceived = ErrorsReceived,
        };
        init => _nullableCounters = value;
    }
}

public sealed record UdpStatisticsSnapshot(
    long DatagramsReceived,
    long DatagramsSent,
    long IncomingDatagramsDiscarded,
    long IncomingDatagramsWithErrors)
{
    private readonly UdpStatisticsCounters? _nullableCounters;

    /// <summary>
    /// The UDP counters, with <c>null</c> for a counter the operating system did not provide.
    /// When this property was not set, it returns the values of the existing counters.
    /// </summary>
    public UdpStatisticsCounters NullableCounters
    {
        get => _nullableCounters ?? new UdpStatisticsCounters
        {
            DatagramsReceived = DatagramsReceived,
            DatagramsSent = DatagramsSent,
            IncomingDatagramsDiscarded = IncomingDatagramsDiscarded,
            IncomingDatagramsWithErrors = IncomingDatagramsWithErrors,
        };
        init => _nullableCounters = value;
    }
}

public sealed record IpStatisticsSnapshot(
    long PacketsReceived,
    long PacketsSent,
    long PacketsForwarded,
    long PacketsDiscarded,
    long PacketsInError);

public sealed record IcmpStatisticsSnapshot(
    long MessagesReceived,
    long MessagesSent,
    long MessagesInError,
    long EchoRequests,
    long EchoReplies,
    long DestinationUnreachable,
    long TimeExceeded);

public sealed record NetworkStackStatistics(
    TcpStatisticsSnapshot? TcpIPv4,
    TcpStatisticsSnapshot? TcpIPv6,
    UdpStatisticsSnapshot? UdpIPv4,
    UdpStatisticsSnapshot? UdpIPv6)
{
    public IpStatisticsSnapshot? IpIPv4 { get; init; }
    public IpStatisticsSnapshot? IpIPv6 { get; init; }
    public IcmpStatisticsSnapshot? IcmpIPv4 { get; init; }
    public IcmpStatisticsSnapshot? IcmpIPv6 { get; init; }
    public bool CombinedFamilies { get; init; }
}

public enum RouteInterfaceStatus
{
    Unspecified = 0,
    Up = 1,
    Down = 2,
    Unknown = 3
}

public sealed record NetworkRouteQuery(
    RouteFamily Family = RouteFamily.All,
    string? Destination = null,
    int? InterfaceIndex = null,
    string? InterfaceName = null,
    string? Gateway = null,
    bool DefaultOnly = false,
    bool ActiveOnly = false);

public sealed record NetworkRoute(
    AddressFamily Family,
    string Destination,
    int PrefixLength,
    string? Mask,
    string Gateway,
    string? InterfaceName,
    int? InterfaceIndex,
    int Metric,
    bool IsPersistent,
    string? Protocol)
{
    public int RouteMetric { get; init; }
    public int? InterfaceMetric { get; init; }
    public int? EffectiveMetric { get; init; }
    public RouteInterfaceStatus InterfaceStatus { get; init; }
    public string? InterfaceAddress { get; init; }
    public IReadOnlyList<string> InterfaceAddresses { get; init; } = [];
    public bool IsOnLink { get; init; }
}

public sealed record NetworkNeighborQuery(
    RouteFamily Family = RouteFamily.All,
    int? InterfaceIndex = null,
    string? InterfaceName = null,
    string? State = null);

public sealed record NetworkNeighbor(
    AddressFamily Family,
    string Address,
    string? MacAddress,
    string? InterfaceName,
    string State,
    int? InterfaceIndex = null,
    string? Vendor = null,
    bool? IsRouter = null,
    bool? IsUnreachable = null,
    long? LastReachable = null);
