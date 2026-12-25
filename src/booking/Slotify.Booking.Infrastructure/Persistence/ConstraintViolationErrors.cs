using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal static class ConstraintViolationErrors
{
    private static readonly Dictionary<string, BookingException> ByConstraint = new(StringComparer.Ordinal);

    public static bool TryGet(string? constraintName, out BookingException error)
    {
        if (constraintName is not null && ByConstraint.TryGetValue(constraintName, out var found))
        {
            error = found;
            return true;
        }

        error = null!;
        return false;
    }
}
