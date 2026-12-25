using Slotify.Payments.Domain;

namespace Slotify.Payments.Tests;

public class DepositCalculatorTests
{
    [Theory]
    [InlineData(5001, 1501)]
    [InlineData(5000, 1500)]
    [InlineData(100, 30)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    [InlineData(DepositCalculator.MaxPriceInCents, 3_000_000)]
    public void Deposit_is_thirty_percent_rounded_up(int price, int expected) =>
        Assert.Equal(expected, DepositCalculator.For(price));

    [Fact]
    public void Deposit_at_the_maximum_price_does_not_overflow()
    {
        var deposit = DepositCalculator.For(DepositCalculator.MaxPriceInCents);

        Assert.True(deposit > 0);
        Assert.True(deposit < DepositCalculator.MaxPriceInCents);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(DepositCalculator.MaxPriceInCents + 1)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void Price_out_of_range_is_rejected(int price) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DepositCalculator.For(price));
}
