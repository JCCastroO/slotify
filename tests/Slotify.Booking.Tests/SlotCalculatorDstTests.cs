using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class SlotCalculatorDstTests
{
    private const string NewYork = "America/New_York";
    private static readonly Guid Professional = Guid.Parse("00000000-0000-0000-0000-00000000000a");

    private static IReadOnlyList<Slot> Run(DateOnly date, DateTimeOffset now, int startHour, int endHour)
    {
        ProfessionalDay professional = new(Professional, [new WorkingInterval(new TimeOnly(startHour, 0), new TimeOnly(endHour, 0))], false);

        var result = SlotCalculator.Calculate(date, NewYork, [professional], [], TimeSpan.FromMinutes(60), now);

        Assert.True(result.TryGetValue(out var slots));
        return slots;
    }

    [Fact]
    public void Spring_forward_skips_the_missing_hour_and_gives_5_slots()
    {
        var now = new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);

        var slots = Run(new DateOnly(2027, 3, 14), now, 1, 4);

        Assert.Equal(
            ["01:00-05:00", "01:15-05:00", "01:30-05:00", "01:45-05:00", "03:00-04:00"],
            slots.Select(slot => slot.StartsAt.ToString("HH:mmzzz")));
    }

    [Fact]
    public void Fall_back_counts_the_extra_hour_and_gives_13_slots()
    {
        var now = new DateTimeOffset(2027, 11, 3, 12, 0, 0, TimeSpan.Zero);

        var slots = Run(new DateOnly(2027, 11, 7), now, 0, 3);

        Assert.Equal(13, slots.Count);
        Assert.Equal(TimeSpan.FromHours(-4), slots[0].StartsAt.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), slots[^1].StartsAt.Offset);
        Assert.All(slots, slot => Assert.Equal(TimeSpan.FromHours(1), slot.EndsAt.UtcDateTime - slot.StartsAt.UtcDateTime));
    }
}
