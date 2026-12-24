using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class DayOff
{
    public const int MaxDays = 366;

    private DayOff()
    {
    }

    private DayOff(Guid businessId, Guid professionalId, DateOnly startDate, DateOnly endDate)
    {
        Id = Guid.CreateVersion7();
        BusinessId = businessId;
        ProfessionalId = professionalId;
        StartDate = startDate;
        EndDate = endDate;
    }

    public Guid Id { get; private set; }

    public Guid BusinessId { get; private set; }

    public Guid ProfessionalId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public int Days => EndDate.DayNumber - StartDate.DayNumber + 1;

    public static Result<DayOff> Create(Guid businessId, Guid professionalId, DateOnly startDate, DateOnly endDate)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        if (professionalId == Guid.Empty)
        {
            throw new ArgumentException("The professional id must not be empty.", nameof(professionalId));
        }

        return IsValidRange(startDate, endDate)
            ? Result.Success(new DayOff(businessId, professionalId, startDate, endDate))
            : Result.Error<DayOff>(CatalogErrors.DayOffInvalid(
                new Dictionary<string, string[]> { ["endDate"] = [CatalogErrors.DayOffRangeMessage] }));
    }

    public static bool IsValidRange(DateOnly startDate, DateOnly endDate) =>
        endDate >= startDate && endDate.DayNumber - startDate.DayNumber + 1 <= MaxDays;

    public static bool OverlapsAny(DayOff candidate, IEnumerable<DayOff> existing)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(existing);
        return existing.Any(candidate.Overlaps);
    }

    public bool Overlaps(DayOff other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return StartDate <= other.EndDate && other.StartDate <= EndDate;
    }

    public override string ToString() => $"{nameof(DayOff)} of {ProfessionalId}";
}
