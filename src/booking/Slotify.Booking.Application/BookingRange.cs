using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

internal static class BookingRange
{
    public static BookingException? Validate(string? fromText, string? toText, TimeSpan maxLength, out DateTimeOffset from, out DateTimeOffset to)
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

        return to - from > maxLength ? BookingErrors.RangeTooLong((int)maxLength.TotalDays) : null;
    }

    public static string Outcome(BookingException error) => error.Code.Split('.')[^1];
}
