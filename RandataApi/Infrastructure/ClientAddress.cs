using System.Net;
using System.Net.Sockets;

namespace RandataApi.Infrastructure;

public static class ClientAddress
{
    public static IPAddress? Of(HttpContext context) =>
        context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4() : context.Connection.RemoteIpAddress;

    /// <summary>The first bits of the address, the others set to 0.</summary>
    public static IPAddress NetworkOf(IPAddress address, int ipv4Bits, int ipv6Bits)
    {
        var bits = address.AddressFamily == AddressFamily.InterNetwork ? ipv4Bits : ipv6Bits;
        var bytes = address.GetAddressBytes();
        for (var index = 0; index < bytes.Length; index++)
        {
            var bitsKept = Math.Clamp(bits - index * 8, 0, 8);
            bytes[index] &= (byte)(0xFF << (8 - bitsKept));
        }
        return new IPAddress(bytes);
    }
}
