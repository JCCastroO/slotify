namespace Slotify.Catalog.Contracts;

public sealed record SchedulingQuery(
    Guid BusinessId,
    Guid ServiceId,
    Guid? ProfessionalId,
    DateOnly From,
    DateOnly To)
{
    public const int MaxRangeDays = 62;
}
