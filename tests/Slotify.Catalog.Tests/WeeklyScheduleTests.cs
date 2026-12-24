using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class WeeklyScheduleTests
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ProfessionalId = Guid.NewGuid();

    [Fact]
    public void Replace_stores_a_valid_week_and_a_missing_day_has_no_work()
    {
        var schedule = NewSchedule();

        var result = schedule.Replace([Day(1, ("09:00", "12:00"), ("13:00", "18:00")), Day(7, ("08:00", "10:00"))]);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, schedule.Intervals.Count);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Monday, DayOfWeek.Sunday], schedule.Intervals.Select(i => i.Day));
        Assert.DoesNotContain(schedule.Intervals, i => i.Day == DayOfWeek.Tuesday);
        Assert.All(schedule.Intervals, i =>
        {
            Assert.Equal(7, i.Id.Version);
            Assert.Equal(BusinessId, i.BusinessId);
            Assert.Equal(ProfessionalId, i.ProfessionalId);
        });
    }

    [Fact]
    public void Replace_with_an_empty_list_clears_the_week()
    {
        var schedule = NewSchedule();
        schedule.Replace([Day(1, ("09:00", "12:00"))]);

        Assert.True(schedule.Replace([]).IsSuccess);

        Assert.Empty(schedule.Intervals);
    }

    [Fact]
    public void Replace_accepts_a_day_with_no_intervals()
    {
        var schedule = NewSchedule();

        Assert.True(schedule.Replace([Day(2)]).IsSuccess);
        Assert.Empty(schedule.Intervals);
    }

    [Fact]
    public void Overlapping_intervals_are_rejected_on_the_later_one()
    {
        var schedule = NewSchedule();

        var result = schedule.Replace([Day(1, ("09:00", "12:00"), ("11:00", "14:00"))]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.intervals_overlap", error.Code);
        Assert.Equal(["days[0].intervals[1]"], Fields(error).Keys);
    }

    [Fact]
    public void Overlap_is_detected_when_the_later_interval_comes_first_in_the_list()
    {
        var result = NewSchedule().Replace([Day(3, ("11:00", "14:00"), ("09:00", "12:00"))]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal(["days[0].intervals[0]"], Fields(error).Keys);
    }

    [Fact]
    public void Touching_intervals_are_accepted()
    {
        var schedule = NewSchedule();

        Assert.True(schedule.Replace([Day(1, ("09:00", "12:00"), ("12:00", "14:00"))]).IsSuccess);
        Assert.Equal(2, schedule.Intervals.Count);
    }

    [Fact]
    public void The_same_interval_twice_overlaps()
    {
        var error = Assert.IsType<CatalogException>(
            NewSchedule().Replace([Day(1, ("09:00", "12:00"), ("09:00", "12:00"))]).Exception);

        Assert.Equal("catalog.validation.intervals_overlap", error.Code);
    }

    [Fact]
    public void Four_intervals_are_accepted_and_five_are_rejected()
    {
        Assert.True(NewSchedule().Replace([Day(1, ("06:00", "07:00"), ("08:00", "09:00"), ("10:00", "11:00"), ("12:00", "13:00"))]).IsSuccess);

        var result = NewSchedule().Replace(
            [Day(1, ("06:00", "07:00"), ("08:00", "09:00"), ("10:00", "11:00"), ("12:00", "13:00"), ("14:00", "15:00"))]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.invalid_interval", error.Code);
        Assert.Equal(["days[0].intervals"], Fields(error).Keys);
    }

    [Fact]
    public void Duplicate_day_entries_are_rejected_on_the_second_entry()
    {
        var result = NewSchedule().Replace([Day(1, ("09:00", "10:00")), Day(2, ("09:00", "10:00")), Day(1, ("11:00", "12:00"))]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.invalid_interval", error.Code);
        Assert.Equal(["days[2].day"], Fields(error).Keys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(-1)]
    public void Unknown_days_are_rejected(int day)
    {
        var error = Assert.IsType<CatalogException>(NewSchedule().Replace([Day(day, ("09:00", "10:00"))]).Exception);

        Assert.Equal(["days[0].day"], Fields(error).Keys);
    }

    [Theory]
    [InlineData("09:00", "09:00")]
    [InlineData("10:00", "09:00")]
    [InlineData("09:01", "10:00")]
    [InlineData("09:00", "10:03")]
    [InlineData("09:00", "23:56")]
    [InlineData("09:00", "24:00")]
    [InlineData("9am", "10:00")]
    [InlineData("09:00", null)]
    [InlineData(null, "10:00")]
    [InlineData("", "")]
    public void Invalid_intervals_are_rejected(string? start, string? end)
    {
        var error = Assert.IsType<CatalogException>(NewSchedule().Replace([Day(1, (start, end))]).Exception);

        Assert.Equal("catalog.validation.invalid_interval", error.Code);
        Assert.Equal(["days[0].intervals[0]"], Fields(error).Keys);
    }

    [Theory]
    [InlineData("00:00", "00:05")]
    [InlineData("23:50", "23:55")]
    [InlineData("00:00", "23:55")]
    public void Boundary_intervals_are_accepted(string start, string end) =>
        Assert.True(NewSchedule().Replace([Day(1, (start, end))]).IsSuccess);

    [Fact]
    public void All_field_errors_are_reported_at_once()
    {
        var result = NewSchedule().Replace(
        [
            Day(1, ("09:01", "10:00"), ("10:00", "09:00")),
            Day(1, ("09:00", "10:00")),
            Day(9),
        ]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal(
            ["days[0].intervals[0]", "days[0].intervals[1]", "days[1].day", "days[2].day"],
            Fields(error).Keys.Order());
    }

    [Fact]
    public void Invalid_wins_over_overlap_in_the_reported_code()
    {
        var result = NewSchedule().Replace([Day(1, ("09:00", "12:00"), ("11:00", "14:00"), ("09:03", "10:00"))]);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.invalid_interval", error.Code);
        Assert.Equal(["days[0].intervals[2]"], Fields(error).Keys);
    }

    [Fact]
    public void A_failed_replace_leaves_the_aggregate_unchanged()
    {
        var schedule = NewSchedule();
        schedule.Replace([Day(1, ("09:00", "12:00"))]);
        var before = schedule.Intervals.ToArray();

        Assert.False(schedule.Replace([Day(2, ("09:00", "10:00")), Day(3, ("09:07", "10:00"))]).IsSuccess);

        Assert.Equal(before, schedule.Intervals);
    }

    [Fact]
    public void Constructor_throws_for_empty_ids()
    {
        Assert.Throws<ArgumentException>(() => new WeeklySchedule(Guid.Empty, ProfessionalId));
        Assert.Throws<ArgumentException>(() => new WeeklySchedule(BusinessId, Guid.Empty));
    }

    [Fact]
    public void WorkingInterval_create_returns_a_result()
    {
        var ok = WorkingInterval.Create(BusinessId, ProfessionalId, DayOfWeek.Friday, new TimeOnly(9, 0), new TimeOnly(12, 0));
        var bad = WorkingInterval.Create(BusinessId, ProfessionalId, DayOfWeek.Friday, new TimeOnly(9, 0), new TimeOnly(23, 59));

        Assert.True(ok.TryGetValue(out var interval));
        Assert.Equal(new TimeOnly(12, 0), interval.End);
        Assert.Equal("catalog.validation.invalid_interval", Assert.IsType<CatalogException>(bad.Exception).Code);
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 1)]
    [InlineData(DayOfWeek.Tuesday, 2)]
    [InlineData(DayOfWeek.Wednesday, 3)]
    [InlineData(DayOfWeek.Thursday, 4)]
    [InlineData(DayOfWeek.Friday, 5)]
    [InlineData(DayOfWeek.Saturday, 6)]
    [InlineData(DayOfWeek.Sunday, 7)]
    public void IsoDay_maps_both_ways(DayOfWeek day, int iso)
    {
        Assert.Equal(iso, IsoDay.ToIso(day));
        Assert.True(IsoDay.TryFromIso(iso, out var back));
        Assert.Equal(day, back);
    }

    [Fact]
    public void Sunday_replaces_and_reads_back_as_sunday()
    {
        var schedule = NewSchedule();
        schedule.Replace([Day(7, ("09:00", "10:00"))]);

        Assert.Equal(DayOfWeek.Sunday, Assert.Single(schedule.Intervals).Day);
    }

    private static WeeklySchedule NewSchedule() => new(BusinessId, ProfessionalId);

    private static DayInput Day(int day, params (string? Start, string? End)[] intervals) =>
        new(day, intervals.Select(i => new IntervalInput(i.Start, i.End)).ToArray());

    private static Dictionary<string, string[]> Fields(CatalogException error) =>
        Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
}
