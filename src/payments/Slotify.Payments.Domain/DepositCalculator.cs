namespace Slotify.Payments.Domain;

public static class DepositCalculator
{
    public const int Percent = 30;

    public const int MaxPriceInCents = 10_000_000;

    public static int For(int priceInCents)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(priceInCents);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(priceInCents, MaxPriceInCents);

        return (int)(((long)priceInCents * Percent + 99) / 100);
    }
}
