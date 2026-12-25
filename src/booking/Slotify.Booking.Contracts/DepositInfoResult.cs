namespace Slotify.Booking.Contracts;

public sealed record DepositInfoResult(DepositInfoStatus Status, DepositInfo? Info)
{
    public static DepositInfoResult NotFound { get; } = new(DepositInfoStatus.NotFound, null);

    public static DepositInfoResult Found(DepositInfo info) => new(DepositInfoStatus.Found, info);
}
