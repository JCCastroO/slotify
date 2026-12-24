namespace Slotify.Booking.Domain;

public sealed record BookedService
{
    public BookedService(string name, int durationMinutes, int priceInCents, string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(priceInCents);

        Name = name;
        DurationMinutes = durationMinutes;
        PriceInCents = priceInCents;
        Currency = currency;
    }

    public string Name { get; }

    public int DurationMinutes { get; }

    public int PriceInCents { get; }

    public string Currency { get; }
}
