using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

internal static class BookingRange
{
    public static BookingException? Validate(string? fromText, string? toText, int maxDays, out DateTimeOffset from, out DateTimeOffset to)
    {
        from = default;
        to = default;
        if (!OffsetTimestamp.TryParse(fromText, out from) || !OffsetTimestamp.TryParse(toText, out to))
        {
            return BookingErrors.InvalidRange;
        }

        if (to <= from)
        {
            return BookingErrors.RangeNotAscending;
        }

        return to - from > TimeSpan.FromDays(maxDays) ? BookingErrors.RangeTooLong(maxDays) : null;
    }

    public static string Outcome(BookingException error) => error.Code.Split('.')[^1];
}
