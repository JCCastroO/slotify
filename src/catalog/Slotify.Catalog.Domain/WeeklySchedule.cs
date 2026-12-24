using OperationResult;

namespace Slotify.Catalog.Domain;

public sealed class WeeklySchedule
{
    public const int MaxIntervalsPerDay = 4;

    private readonly List<WorkingInterval> _intervals = [];

    private WeeklySchedule()
    {
    }

    public WeeklySchedule(Guid businessId, Guid professionalId, IEnumerable<WorkingInterval>? intervals = null)
    {
        if (businessId == Guid.Empty)
        {
            throw new ArgumentException("The business id must not be empty.", nameof(businessId));
        }

        if (professionalId == Guid.Empty)
        {
            throw new ArgumentException("The professional id must not be empty.", nameof(professionalId));
        }

        BusinessId = businessId;
        ProfessionalId = professionalId;
        if (intervals is not null)
        {
            _intervals.AddRange(intervals);
        }
    }

    public Guid BusinessId { get; private set; }

    public Guid ProfessionalId { get; private set; }

    public IReadOnlyList<WorkingInterval> Intervals => _intervals;

    public Result Replace(IReadOnlyList<DayInput>? days)
    {
        var fieldErrors = new Dictionary<string, string[]>();
        var overlapErrors = new Dictionary<string, string[]>();
        var next = new List<WorkingInterval>();
        var seenDays = new HashSet<int>();

        for (var i = 0; i < (days?.Count ?? 0); i++)
        {
            var day = days![i];
            if (day is null || !IsoDay.TryFromIso(day.Day, out var dayOfWeek) || !seenDays.Add(day.Day))
            {
                fieldErrors[$"days[{i}].day"] = [DayMessage];
                continue;
            }

            var intervals = day.Intervals ?? [];
            if (intervals.Count > MaxIntervalsPerDay)
            {
                fieldErrors[$"days[{i}].intervals"] = [CountMessage];
            }

            var valid = new List<(int Index, WorkingInterval Interval)>();
            for (var j = 0; j < intervals.Count; j++)
            {
                if (TryBuild(dayOfWeek, intervals[j], out var interval))
                {
                    valid.Add((j, interval));
                }
                else
                {
                    fieldErrors[$"days[{i}].intervals[{j}]"] = [CatalogErrors.IntervalMessage];
                }
            }

            CollectOverlaps(i, valid, overlapErrors);
            next.AddRange(valid.Select(item => item.Interval));
        }

        if (fieldErrors.Count > 0)
        {
            return Result.Error(CatalogErrors.InvalidInterval(fieldErrors));
        }

        if (overlapErrors.Count > 0)
        {
            return Result.Error(CatalogErrors.IntervalsOverlap(overlapErrors));
        }

        _intervals.Clear();
        _intervals.AddRange(next);
        return Result.Success();
    }

    public override string ToString() => $"{nameof(WeeklySchedule)} of {ProfessionalId}";

    private static string DayMessage => "The day must be unique and between 1 (Monday) and 7 (Sunday).";

    private static string CountMessage => $"A day can have at most {MaxIntervalsPerDay} intervals.";

    private bool TryBuild(DayOfWeek day, IntervalInput? input, out WorkingInterval interval)
    {
        interval = null!;
        if (input is null
            || !WorkingInterval.TryParse(input.Start, out var start)
            || !WorkingInterval.TryParse(input.End, out var end)
            || !WorkingInterval.IsValid(start, end))
        {
            return false;
        }

        interval = WorkingInterval.CreateValidated(BusinessId, ProfessionalId, day, start, end);
        return true;
    }

    private static void CollectOverlaps(
        int dayIndex,
        List<(int Index, WorkingInterval Interval)> valid,
        Dictionary<string, string[]> overlapErrors)
    {
        WorkingInterval? previous = null;
        foreach (var (index, interval) in valid.OrderBy(item => item.Interval.Start).ThenBy(item => item.Index))
        {
            if (previous is not null && interval.Start < previous.End)
            {
                overlapErrors[$"days[{dayIndex}].intervals[{index}]"] = [OverlapMessage];
            }

            if (previous is null || interval.End > previous.End)
            {
                previous = interval;
            }
        }
    }

    private static string OverlapMessage => "The interval overlaps another interval of the same day.";
}
