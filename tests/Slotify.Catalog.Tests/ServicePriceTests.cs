using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ServicePriceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4500)]
    [InlineData(10_000_000)]
    public void Create_accepts_zero_to_the_maximum_and_uses_brl(int cents)
    {
        Assert.True(ServicePrice.Create(cents).TryGetValue(out var price));
        Assert.Equal(cents, price.InCents);
        Assert.Equal("BRL", price.Currency);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_000_001)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Create_rejects_out_of_range_values(int cents) =>
        Assert.False(ServicePrice.Create(cents).IsSuccess);
}
