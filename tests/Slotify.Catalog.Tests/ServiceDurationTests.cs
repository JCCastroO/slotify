using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ServiceDurationTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(475)]
    [InlineData(480)]
    public void Create_accepts_multiples_of_five_from_5_to_480(int minutes)
    {
        Assert.True(ServiceDuration.Create(minutes).TryGetValue(out var duration));
        Assert.Equal(minutes, duration.Minutes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(485)]
    [InlineData(-5)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Create_rejects_out_of_range_or_off_grid_values(int minutes) =>
        Assert.False(ServiceDuration.Create(minutes).IsSuccess);
}
