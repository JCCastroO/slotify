using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class SlotCalculatorTests
{
    private const string SaoPaulo = "America/Sao_Paulo";
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-3);
    private static readonly DateOnly Day = new(2027, 1, 15);
    private static readonly Guid ProfessionalA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid ProfessionalB = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly DateTimeOffset LongBefore = At(new DateOnly(2027, 1, 1), 8, 0);

    private static DateTimeOffset At(DateOnly date, int hour, int minute) =>
        new(date.Year, date.Month, date.Day, hour, minute, 0, Offset);

    private static WorkingInterval Interval(int startHour, int startMinute, int endHour, int endMinute) =>
        new(new TimeOnly(startHour, startMinute), new TimeOnly(endHour, endMinute));

    private static ProfessionalDay Standard(Guid id) =>
        new(id, [Interval(9, 0, 12, 0), Interval(13, 0, 18, 0)], false);

    private static IReadOnlyList<Slot> Run(
        IReadOnlyList<ProfessionalDay> professionals,
        TimeSpan? duration = null,
        IReadOnlyList<BusyPeriod>? busy = null,
        DateTimeOffset? now = null,
        DateOnly? date = null,
        string zone = SaoPaulo)
    {
        var result = SlotCalculator.Calculate(date ?? Day, zone, professionals, busy ?? [], duration ?? TimeSpan.FromMinutes(60), now ?? LongBefore);
        Assert.True(result.TryGetValue(out var slots));
        return slots;
    }

    [Fact]
    public void Sixty_minutes_without_bookings_gives_26_slots()
    {
        var slots = Run([Standard(ProfessionalA)]);

        Assert.Equal(26, slots.Count);
        Assert.Equal(9, slots.Count(slot => slot.StartsAt < At(Day, 12, 0)));
        Assert.Equal(17, slots.Count(slot => slot.StartsAt >= At(Day, 13, 0)));
    }

    [Fact]
    public void Slots_carry_the_business_zone_offset_and_the_duration()
    {
        var slots = Run([Standard(ProfessionalA)]);

        Assert.Equal(At(Day, 9, 0), slots[0].StartsAt);
        Assert.Equal(Offset, slots[0].StartsAt.Offset);
        Assert.Equal(At(Day, 10, 0), slots[0].EndsAt);
        Assert.Equal(Offset, slots[0].EndsAt.Offset);
    }

    [Fact]
    public void A_booking_from_ten_to_eleven_leaves_19_slots()
    {
        var busy = new BusyPeriod(ProfessionalA, At(Day, 10, 0).ToUniversalTime(), At(Day, 11, 0).ToUniversalTime());

        var slots = Run([Standard(ProfessionalA)], busy: [busy]);

        Assert.Equal(19, slots.Count);
        Assert.Equal([At(Day, 9, 0), At(Day, 11, 0)], slots.Where(slot => slot.StartsAt < At(Day, 12, 0)).Select(slot => slot.StartsAt));
    }

    [Fact]
    public void Now_at_0920_leaves_24_slots_and_the_first_is_0930()
    {
        var slots = Run([Standard(ProfessionalA)], now: At(Day, 9, 20));

        Assert.Equal(24, slots.Count);
        Assert.Equal(At(Day, 9, 30), slots[0].StartsAt);
    }

    [Fact]
    public void A_candidate_starting_exactly_at_now_is_dropped()
    {
        var slots = Run([Standard(ProfessionalA)], now: At(Day, 9, 15));

        Assert.Equal(At(Day, 9, 30), slots[0].StartsAt);
    }

    [Fact]
    public void Two_hundred_forty_minutes_gives_5_slots_from_1300_to_1400()
    {
        var slots = Run([Standard(ProfessionalA)], duration: TimeSpan.FromMinutes(240));

        Assert.Equal(5, slots.Count);
        Assert.Equal(At(Day, 13, 0), slots[0].StartsAt);
        Assert.Equal(At(Day, 14, 0), slots[^1].StartsAt);
    }

    [Fact]
    public void A_day_off_gives_no_slots()
    {
        var slots = Run([Standard(ProfessionalA) with { IsDayOff = true }]);

        Assert.Empty(slots);
    }

    [Fact]
    public void Touching_intervals_are_merged_so_a_slot_can_span_the_join()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(9, 0, 10, 0), Interval(10, 0, 11, 0)], false);

        var slots = Run([professional]);

        Assert.Equal([At(Day, 9, 0), At(Day, 9, 15), At(Day, 9, 30), At(Day, 9, 45), At(Day, 10, 0)], slots.Select(slot => slot.StartsAt));
    }

    [Fact]
    public void Intervals_given_out_of_order_and_overlapping_are_merged()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(10, 0, 11, 0), Interval(9, 0, 10, 30)], false);

        var slots = Run([professional]);

        Assert.Equal(5, slots.Count);
    }

    [Fact]
    public void Intervals_with_a_gap_are_not_merged()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(9, 0, 10, 0), Interval(10, 30, 11, 30)], false);

        var slots = Run([professional]);

        Assert.DoesNotContain(slots, slot => slot.StartsAt > At(Day, 9, 0) && slot.StartsAt < At(Day, 10, 30) && slot.EndsAt > At(Day, 10, 0));
    }

    [Fact]
    public void An_interval_whose_end_is_not_after_its_start_is_dropped()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(12, 0, 12, 0), Interval(14, 0, 13, 0)], false);

        Assert.Empty(Run([professional]));
    }

    [Fact]
    public void The_interval_start_is_inclusive_and_its_end_is_exclusive()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(9, 0, 10, 0)], false);

        var slots = Run([professional]);

        Assert.Single(slots);
        Assert.Equal(At(Day, 9, 0), slots[0].StartsAt);
        Assert.Equal(At(Day, 10, 0), slots[0].EndsAt);
    }

    [Fact]
    public void A_busy_period_ending_exactly_at_the_slot_start_does_not_block_it()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(9, 0, 11, 0)], false);
        var busy = new BusyPeriod(ProfessionalA, At(Day, 8, 0).ToUniversalTime(), At(Day, 9, 0).ToUniversalTime());

        var slots = Run([professional], busy: [busy]);

        Assert.Equal(At(Day, 9, 0), slots[0].StartsAt);
    }

    [Fact]
    public void A_busy_period_starting_exactly_at_the_slot_end_does_not_block_it()
    {
        var professional = new ProfessionalDay(ProfessionalA, [Interval(9, 0, 11, 0)], false);
        var busy = new BusyPeriod(ProfessionalA, At(Day, 10, 0).ToUniversalTime(), At(Day, 11, 0).ToUniversalTime());

        var slots = Run([professional], busy: [busy]);

        Assert.Equal(At(Day, 9, 0), slots[0].StartsAt);
        Assert.DoesNotContain(slots, slot => slot.StartsAt == At(Day, 9, 15));
    }

    [Fact]
    public void A_busy_period_of_one_professional_does_not_block_another()
    {
        var busy = new BusyPeriod(ProfessionalA, At(Day, 9, 0).ToUniversalTime(), At(Day, 18, 0).ToUniversalTime());

        var slots = Run([Standard(ProfessionalA), Standard(ProfessionalB)], busy: [busy]);

        Assert.Equal(26, slots.Count);
        Assert.All(slots, slot => Assert.Equal(ProfessionalB, slot.ProfessionalId));
    }

    [Fact]
    public void Slots_are_sorted_by_start_then_professional_id()
    {
        var slots = Run([Standard(ProfessionalB), Standard(ProfessionalA)]);

        Assert.Equal(52, slots.Count);
        Assert.Equal(slots.OrderBy(slot => slot.StartsAt).ThenBy(slot => slot.ProfessionalId), slots);
        Assert.Equal(ProfessionalA, slots[0].ProfessionalId);
        Assert.Equal(ProfessionalB, slots[1].ProfessionalId);
        Assert.Equal(slots[0].StartsAt, slots[1].StartsAt);
    }

    [Fact]
    public void A_past_date_gives_no_slots()
    {
        var now = At(Day, 8, 0);

        Assert.Empty(Run([Standard(ProfessionalA)], now: now, date: Day.AddDays(-1)));
    }

    [Fact]
    public void Today_gives_slots_and_day_60_gives_slots_but_day_61_gives_none()
    {
        var now = At(Day, 8, 0);

        Assert.NotEmpty(Run([Standard(ProfessionalA)], now: now, date: Day));
        Assert.NotEmpty(Run([Standard(ProfessionalA)], now: now, date: Day.AddDays(60)));
        Assert.Empty(Run([Standard(ProfessionalA)], now: now, date: Day.AddDays(61)));
    }

    [Fact]
    public void Today_is_evaluated_in_the_business_zone_not_in_utc()
    {
        var now = new DateTimeOffset(2027, 1, 16, 1, 0, 0, TimeSpan.Zero);

        Assert.Empty(Run([Standard(ProfessionalA)], now: now, date: new DateOnly(2027, 1, 14)));
        Assert.NotEmpty(Run([Standard(ProfessionalA)], now: now, date: new DateOnly(2027, 3, 16)));
        Assert.Empty(Run([Standard(ProfessionalA)], now: now, date: new DateOnly(2027, 3, 17)));
    }

    [Fact]
    public void No_professionals_gives_an_empty_list()
    {
        Assert.Empty(Run([]));
    }

    [Fact]
    public void A_non_positive_duration_gives_no_slots()
    {
        Assert.Empty(Run([Standard(ProfessionalA)], duration: TimeSpan.Zero));
    }

    [Fact]
    public void An_unknown_time_zone_fails_with_its_code_and_never_falls_back_to_utc()
    {
        var result = SlotCalculator.Calculate(Day, "Mars/Olympus_Mons", [Standard(ProfessionalA)], [], TimeSpan.FromMinutes(60), LongBefore);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<BookingException>(result.Exception);
        Assert.Equal("booking.slots.unknown_time_zone", error.Code);
    }
}
