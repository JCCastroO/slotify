using NodaTime;
using OperationResult;

namespace Slotify.Booking.Domain;

public static class SlotCalculator
{
    public static Result<IReadOnlyList<Slot>> Calculate(
        DateOnly date,
        string timeZoneId,
        IReadOnlyList<ProfessionalDay> professionals,
        IReadOnlyList<BusyPeriod> busyPeriods,
        TimeSpan duration,
        DateTimeOffset now)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZoneId);
        if (zone is null)
        {
            return Result.Error<IReadOnlyList<Slot>>(BookingErrors.UnknownTimeZone);
        }

        var localDate = new LocalDate(date.Year, date.Month, date.Day);
        var nowInstant = Instant.FromDateTimeOffset(now);
        var today = nowInstant.InZone(zone).Date;
        if (duration <= TimeSpan.Zero || localDate < today || localDate > today.PlusDays(SlotRules.HorizonDays))
        {
            return Result.Success<IReadOnlyList<Slot>>([]);
        }

        var length = Duration.FromTimeSpan(duration);
        var step = Duration.FromTimeSpan(SlotRules.GridStep);
        var busyByProfessional = busyPeriods
            .GroupBy(busy => busy.ProfessionalId)
            .ToDictionary(group => group.Key, group => group.Select(ToInstants).ToArray());

        var slots = new List<Slot>();
        foreach (var professional in professionals.Where(professional => !professional.IsDayOff))
        {
            busyByProfessional.TryGetValue(professional.ProfessionalId, out var busy);
            foreach (var (start, end) in Merge(professional.WorkingIntervals))
            {
                var intervalStart = zone.AtLeniently(localDate + LocalTimeOf(start)).ToInstant();
                var intervalEnd = zone.AtLeniently(localDate + LocalTimeOf(end)).ToInstant();
                if (intervalEnd <= intervalStart)
                {
                    continue;
                }

                for (var candidate = intervalStart; candidate + length <= intervalEnd; candidate += step)
                {
                    var candidateEnd = candidate + length;
                    if (candidate > nowInstant && !Overlaps(busy, candidate, candidateEnd))
                    {
                        slots.Add(new Slot(
                            professional.ProfessionalId,
                            candidate.InZone(zone).ToDateTimeOffset(),
                            candidateEnd.InZone(zone).ToDateTimeOffset()));
                    }
                }
            }
        }

        return Result.Success<IReadOnlyList<Slot>>(
            slots.OrderBy(slot => slot.StartsAt).ThenBy(slot => slot.ProfessionalId).ToArray());
    }

    public static bool TryGetLocalDate(string timeZoneId, DateTimeOffset instant, out DateOnly date)
    {
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZoneId);
        if (zone is null)
        {
            date = default;
            return false;
        }

        var local = Instant.FromDateTimeOffset(instant).InZone(zone).Date;
        date = new DateOnly(local.Year, local.Month, local.Day);
        return true;
    }

    private static LocalTime LocalTimeOf(TimeOnly time) => new(time.Hour, time.Minute, time.Second);

    private static (Instant Start, Instant End) ToInstants(BusyPeriod busy) =>
        (Instant.FromDateTimeOffset(busy.Start), Instant.FromDateTimeOffset(busy.End));

    private static bool Overlaps((Instant Start, Instant End)[]? busy, Instant start, Instant end) =>
        busy is not null && busy.Any(period => start < period.End && period.Start < end);

    private static List<(TimeOnly Start, TimeOnly End)> Merge(IReadOnlyList<WorkingInterval> intervals)
    {
        var merged = new List<(TimeOnly Start, TimeOnly End)>();
        foreach (var interval in intervals.Where(interval => interval.End > interval.Start).OrderBy(interval => interval.Start))
        {
            if (merged.Count > 0 && interval.Start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, interval.End > merged[^1].End ? interval.End : merged[^1].End);
            }
            else
            {
                merged.Add((interval.Start, interval.End));
            }
        }

        return merged;
    }
}
