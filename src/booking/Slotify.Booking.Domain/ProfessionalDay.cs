namespace Slotify.Booking.Domain;

public sealed record WorkingInterval(TimeOnly Start, TimeOnly End);

public sealed record ProfessionalDay(Guid ProfessionalId, IReadOnlyList<WorkingInterval> WorkingIntervals, bool IsDayOff);
