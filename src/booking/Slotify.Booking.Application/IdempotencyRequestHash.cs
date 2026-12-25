using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Slotify.Booking.Application;

internal static class IdempotencyRequestHash
{
    private const string Version = "v1";

    public static byte[] Compute(Guid businessId, Guid serviceId, Guid professionalId, DateTimeOffset startsAt)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{Version}|{businessId:D}|{serviceId:D}|{professionalId:D}|{startsAt.UtcTicks}");
        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }
}
