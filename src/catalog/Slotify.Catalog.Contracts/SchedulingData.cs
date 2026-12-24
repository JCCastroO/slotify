namespace Slotify.Catalog.Contracts;

public sealed record SchedulingData(
    string TimeZoneId,
    ServiceSnapshot Service,
    IReadOnlyList<ProfessionalSchedule> Professionals);
