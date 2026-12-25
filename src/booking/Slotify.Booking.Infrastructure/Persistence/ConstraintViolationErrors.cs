using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal static class ConstraintViolationErrors
{
    public const string NoOverlapConstraint = "ex_bookings_no_overlap";

    private static readonly Dictionary<string, BookingException> ByConstraint = new(StringComparer.Ordinal)
    {
        [NoOverlapConstraint] = BookingErrors.SlotTaken,
    };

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
