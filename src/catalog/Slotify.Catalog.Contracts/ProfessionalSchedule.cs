namespace Slotify.Catalog.Contracts;

public sealed record ProfessionalSchedule(
    Guid Id,
    IReadOnlyList<WorkingInterval> WorkingIntervals,
    IReadOnlyList<DayOffRange> DaysOff);
