using System.Net;
using System.Net.Sockets;

namespace Vestigium.Helpers.Network;

internal static class BoundIcmpEcho
{
    public static bool PinHolds(Socket socket, int interfaceIndex, string? sourceAddress)
    {
        if (string.IsNullOrWhiteSpace(sourceAddress))
            return true;
        if (!IPAddress.TryParse(sourceAddress.Trim(), out var expected))
            return false;
        if (socket.LocalEndPoint is not IPEndPoint local)
            return false;
        return local.Address.Equals(expected);
    }
}
