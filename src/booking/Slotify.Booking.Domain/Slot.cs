namespace Slotify.Booking.Domain;

public sealed record Slot(Guid ProfessionalId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
