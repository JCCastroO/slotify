using System.Globalization;
using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class WorkingInterval
{
    public const int StepMinutes = 5;
    public static readonly TimeOnly LatestEnd = new(23, 55);

    private WorkingInterval()
    {
    }

    private WorkingInterval(Guid businessId, Guid professionalId, DayOfWeek day, TimeOnly start, TimeOnly end)
    {
        Id = Guid.CreateVersion7();
        BusinessId = businessId;
        ProfessionalId = professionalId;
        Day = day;
        Start = start;
        End = end;
    }

    public Guid Id { get; private set; }

    public Guid BusinessId { get; private set; }

    public Guid ProfessionalId { get; private set; }

    public DayOfWeek Day { get; private set; }

    public TimeOnly Start { get; private set; }

    public TimeOnly End { get; private set; }

    public static Result<WorkingInterval> Create(Guid businessId, Guid professionalId, DayOfWeek day, TimeOnly start, TimeOnly end) =>
        IsValid(start, end)
            ? Result.Success(new WorkingInterval(businessId, professionalId, day, start, end))
            : Result.Error<WorkingInterval>(CatalogErrors.InvalidInterval(
                new Dictionary<string, string[]> { ["interval"] = [CatalogErrors.IntervalMessage] }));

    public static bool IsValid(TimeOnly start, TimeOnly end) =>
        IsOnGrid(start) && IsOnGrid(end) && start < end && end <= LatestEnd;

    internal static bool TryParse(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    internal static WorkingInterval CreateValidated(Guid businessId, Guid professionalId, DayOfWeek day, TimeOnly start, TimeOnly end) =>
        new(businessId, professionalId, day, start, end);

    private static bool IsOnGrid(TimeOnly time) => time.Minute % StepMinutes == 0 && time.Second == 0 && time.Millisecond == 0;
}
