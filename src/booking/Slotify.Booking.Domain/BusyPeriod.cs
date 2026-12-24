namespace Slotify.Booking.Domain;

public sealed record BusyPeriod(Guid ProfessionalId, DateTimeOffset Start, DateTimeOffset End);
