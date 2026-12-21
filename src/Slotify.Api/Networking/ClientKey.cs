using System.Net;
using System.Net.Sockets;

namespace Slotify.Api.Networking;

internal static class ClientKey
{
    public const string Unknown = "unknown";

    private const int Ipv6NetworkBytes = 8;

    public static string From(HttpContext context) => From(context.Connection.RemoteIpAddress);

    public static string From(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[Ipv6NetworkBytes..].Clear();
        return new IPAddress(bytes) + "/64";
    }
}
