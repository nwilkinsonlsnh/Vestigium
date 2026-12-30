using System.Net.Sockets;

namespace Vestigium.Helpers.Network;

/// <summary>
/// Options for <see cref="NetworkHelper.GetEgressAsync"/>.
/// </summary>
/// <param name="InterfaceIndex">Optional local interface index (0 lets the stack choose).</param>
/// <param name="SourceAddress">Optional local IPv4 or IPv6 source address.</param>
/// <param name="Family">Address family to resolve for the target (<see cref="RouteFamily.All"/> by default).</param>
public sealed record NetworkEgressQuery(
    int InterfaceIndex = 0,
    string? SourceAddress = null,
    RouteFamily Family = RouteFamily.All);

/// <summary>
/// Outgoing adapter and MTU information resolved for a destination.
/// </summary>
/// <param name="ResolvedAddress">Resolved destination IP address.</param>
/// <param name="Family">Address family of <paramref name="ResolvedAddress"/>.</param>
/// <param name="AdapterId">Identifier of the selected local adapter.</param>
/// <param name="AdapterName">Name of the selected local adapter.</param>
/// <param name="InterfaceIndex">Interface index for <paramref name="Family"/> when available.</param>
/// <param name="SourceAddress">Selected local source address on the adapter when available.</param>
/// <param name="Mtu">Interface MTU in bytes for <paramref name="Family"/>, or <c>null</c> when unknown. Windows reports its loopback MTU as 0xFFFFFFFF, which is returned as <c>null</c>.</param>
/// <param name="MaxPayload">Maximum ICMP payload in bytes (<paramref name="Mtu"/> minus IP and ICMP headers), or <c>null</c> when <paramref name="Mtu"/> is unknown.</param>
public sealed record NetworkEgress(
    string ResolvedAddress,
    AddressFamily Family,
    string AdapterId,
    string AdapterName,
    int? InterfaceIndex,
    string? SourceAddress,
    int? Mtu,
    int? MaxPayload);
