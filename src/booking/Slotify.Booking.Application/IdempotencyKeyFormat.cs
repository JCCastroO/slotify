namespace Slotify.Booking.Application;

internal static class IdempotencyKeyFormat
{
    public const int MaxLength = 100;

    public static bool IsValid(string? key) =>
        key is { Length: >= 1 and <= MaxLength } && key.All(character => character is >= '\u0021' and <= '\u007E');
}
