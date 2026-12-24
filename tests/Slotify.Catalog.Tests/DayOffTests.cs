using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class DayOffTests
{
    private static readonly Guid BusinessId = Guid.NewGuid();
    private static readonly Guid ProfessionalId = Guid.NewGuid();
    private static readonly DateOnly Start = new(2027, 1, 4);

    [Fact]
    public void Create_accepts_a_single_day_with_the_same_date_twice()
    {
        var result = DayOff.Create(BusinessId, ProfessionalId, Start, Start);

        Assert.True(result.IsSuccess);
        var dayOff = Value(result);
        Assert.Equal(7, dayOff.Id.Version);
        Assert.Equal(BusinessId, dayOff.BusinessId);
        Assert.Equal(ProfessionalId, dayOff.ProfessionalId);
        Assert.Equal(Start, dayOff.StartDate);
        Assert.Equal(Start, dayOff.EndDate);
        Assert.Equal(1, dayOff.Days);
    }

    [Fact]
    public void Create_rejects_an_end_before_the_start()
    {
        var result = DayOff.Create(BusinessId, ProfessionalId, Start, Start.AddDays(-1));

        AssertInvalid(result.Exception);
    }

    [Fact]
    public void Create_accepts_exactly_366_days()
    {
        var result = DayOff.Create(BusinessId, ProfessionalId, Start, Start.AddDays(365));

        Assert.True(result.IsSuccess);
        Assert.Equal(366, Value(result).Days);
    }

    [Fact]
    public void Create_rejects_367_days()
    {
        var result = DayOff.Create(BusinessId, ProfessionalId, Start, Start.AddDays(366));

        AssertInvalid(result.Exception);
    }

    [Fact]
    public void Create_rejects_empty_ids()
    {
        Assert.Throws<ArgumentException>(() => { DayOff.Create(Guid.Empty, ProfessionalId, Start, Start); });
        Assert.Throws<ArgumentException>(() => { DayOff.Create(BusinessId, Guid.Empty, Start, Start); });
    }

    [Theory]
    [InlineData(1, 10, 10, 20, true)]
    [InlineData(1, 10, 11, 20, false)]
    [InlineData(11, 20, 1, 10, false)]
    [InlineData(1, 10, 5, 6, true)]
    [InlineData(5, 6, 1, 10, true)]
    [InlineData(5, 5, 5, 5, true)]
    [InlineData(1, 3, 10, 12, false)]
    public void Overlaps_includes_both_ends(int s1, int e1, int s2, int e2, bool expected)
    {
        var a = Range(s1, e1);
        var b = Range(s2, e2);

        Assert.Equal(expected, a.Overlaps(b));
        Assert.Equal(expected, b.Overlaps(a));
    }

    [Fact]
    public void Overlap_check_against_a_list_finds_a_clash()
    {
        var existing = new[] { Range(1, 5), Range(10, 15) };

        Assert.True(DayOff.OverlapsAny(Range(14, 20), existing));
        Assert.True(DayOff.OverlapsAny(Range(5, 5), existing));
        Assert.False(DayOff.OverlapsAny(Range(6, 9), existing));
        Assert.False(DayOff.OverlapsAny(Range(6, 9), []));
    }

    private static DayOff Range(int startDay, int endDay) =>
        Value(DayOff.Create(BusinessId, ProfessionalId, new DateOnly(2027, 3, startDay), new DateOnly(2027, 3, endDay)));

    private static DayOff Value(OperationResult.Result<DayOff> result) =>
        result.TryGetValue(out var dayOff) ? dayOff : throw new InvalidOperationException();

    private static void AssertInvalid(Exception? exception)
    {
        var error = Assert.IsType<CatalogException>(exception);
        Assert.Equal("catalog.validation.day_off_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["endDate"], fields.Keys);
    }
}
