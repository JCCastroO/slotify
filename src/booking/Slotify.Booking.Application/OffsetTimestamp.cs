using System.Globalization;
using System.Text.RegularExpressions;

namespace Slotify.Booking.Application;

internal static partial class OffsetTimestamp
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    public static bool TryParse(string? value, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return value is not null
            && OffsetSuffix().IsMatch(value)
            && DateTimeOffset.TryParseExact(value, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp);
    }

    [GeneratedRegex(@"(?:[zZ]|[+-]\d{2}:\d{2})$")]
    private static partial Regex OffsetSuffix();
}
