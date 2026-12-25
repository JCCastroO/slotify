namespace Slotify.Booking.Contracts;

public sealed record DepositInfo(int PriceInCents, DepositBookingStatus Status, DateTimeOffset? ExpiresAt);
