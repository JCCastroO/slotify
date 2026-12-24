using CsCheck;
using NodaTime;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class SlotCalculatorPropertyTests
{
    private static readonly Guid ProfessionalA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid ProfessionalB = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly DateTimeOffset Anchor = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string[] Zones = ["America/Sao_Paulo", "America/New_York", "Europe/London", "Australia/Lord_Howe"];

    private sealed record Scenario(
        string Zone,
        DateOnly Date,
        DateTimeOffset Now,
        TimeSpan Duration,
        IReadOnlyList<ProfessionalDay> Professionals,
        IReadOnlyList<BusyPeriod> Busy);

    private static readonly Gen<WorkingInterval[]> Intervals =
        Gen.Select(Gen.Int[0, 600], Gen.Int[15, 300], Gen.Int[0, 120], Gen.Int[15, 300], Gen.Bool)
            .Select((morningStart, morningLength, gap, afternoonLength, hasAfternoon) =>
            {
                var morningEnd = morningStart + morningLength;
                var afternoonStart = morningEnd + gap + 1;
                var afternoonEnd = Math.Min(afternoonStart + afternoonLength, 1439);
                var intervals = new List<WorkingInterval> { new(Minutes(morningStart), Minutes(morningEnd)) };
                if (hasAfternoon && afternoonEnd > afternoonStart)
                {
                    intervals.Add(new WorkingInterval(Minutes(afternoonStart), Minutes(afternoonEnd)));
                }

                return intervals.ToArray();
            });

    private static Gen<BusyPeriod> BusyAround(int dayIndex) =>
        Gen.Select(Gen.Bool, Gen.Int[-24 * 60, 3 * 24 * 60], Gen.Int[1, 600])
            .Select((first, startMinute, length) =>
            {
                var start = Anchor.AddDays(dayIndex).AddMinutes(startMinute);
                return new BusyPeriod(first ? ProfessionalA : ProfessionalB, start, start.AddMinutes(length));
            });

    private static readonly Gen<Scenario> Scenarios =
        Gen.Int[0, 60].SelectMany(dayIndex =>
            Gen.Select(
                Gen.Int[0, Zones.Length - 1],
                Gen.Int[0, 2],
                Gen.Int[0, 24 * 60],
                Gen.Int[15, 300],
                Intervals,
                Intervals,
                Gen.Bool,
                BusyAround(dayIndex).List[0, 12])
                .Select((zoneIndex, dayShift, nowMinute, minutes, hoursA, hoursB, dayOffB, busy) =>
                    new Scenario(
                        Zones[zoneIndex],
                        DateOnly.FromDateTime(Anchor.UtcDateTime.AddDays(dayIndex + dayShift)),
                        Anchor.AddDays(dayIndex).AddMinutes(nowMinute),
                        TimeSpan.FromMinutes(minutes),
                        [new ProfessionalDay(ProfessionalA, hoursA, false), new ProfessionalDay(ProfessionalB, hoursB, dayOffB)],
                        busy)));

    private static TimeOnly Minutes(int minutes) => new(minutes / 60, minutes % 60);

    private static IReadOnlyList<Slot> Calculate(Scenario scenario)
    {
        var result = SlotCalculator.Calculate(scenario.Date, scenario.Zone, scenario.Professionals, scenario.Busy, scenario.Duration, scenario.Now);
        Assert.True(result.TryGetValue(out var slots));
        return slots;
    }

    [Fact]
    public void No_slot_overlaps_a_busy_period_of_its_professional()
    {
        Scenarios.Sample(scenario =>
        {
            foreach (var slot in Calculate(scenario))
            {
                Assert.DoesNotContain(
                    scenario.Busy.Where(busy => busy.ProfessionalId == slot.ProfessionalId),
                    busy => slot.StartsAt < busy.End && busy.Start < slot.EndsAt);
            }
        });
    }

    [Fact]
    public void No_slot_leaves_the_working_hours()
    {
        Scenarios.Sample(scenario =>
        {
            var zone = DateTimeZoneProviders.Tzdb[scenario.Zone];
            var date = new LocalDate(scenario.Date.Year, scenario.Date.Month, scenario.Date.Day);

            foreach (var slot in Calculate(scenario))
            {
                var professional = scenario.Professionals.Single(day => day.ProfessionalId == slot.ProfessionalId);
                Assert.False(professional.IsDayOff);
                Assert.Contains(professional.WorkingIntervals, interval =>
                {
                    var start = zone.AtLeniently(date + new LocalTime(interval.Start.Hour, interval.Start.Minute)).ToDateTimeOffset();
                    var end = zone.AtLeniently(date + new LocalTime(interval.End.Hour, interval.End.Minute)).ToDateTimeOffset();
                    return start <= slot.StartsAt && slot.EndsAt <= end;
                });
            }
        });
    }

    [Fact]
    public void No_slot_starts_at_or_before_now()
    {
        Scenarios.Sample(scenario =>
            Assert.All(Calculate(scenario), slot => Assert.True(slot.StartsAt > scenario.Now)));
    }

    [Fact]
    public void Slots_have_the_requested_duration_and_are_sorted()
    {
        Scenarios.Sample(scenario =>
        {
            var slots = Calculate(scenario);

            Assert.All(slots, slot => Assert.Equal(scenario.Duration, slot.EndsAt - slot.StartsAt));
            Assert.Equal(slots.OrderBy(slot => slot.StartsAt).ThenBy(slot => slot.ProfessionalId), slots);
        });
    }

    [Fact]
    public void An_empty_candidate_set_gives_an_empty_list()
    {
        Scenarios.Sample(scenario =>
        {
            var result = SlotCalculator.Calculate(scenario.Date, scenario.Zone, [], scenario.Busy, scenario.Duration, scenario.Now);

            Assert.True(result.TryGetValue(out var slots));
            Assert.Empty(slots);
        });
    }
}
