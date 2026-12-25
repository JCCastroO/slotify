namespace Slotify.Booking.Contracts;

public interface IBookingDepositContract
{
    Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken);

    Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken);
}
