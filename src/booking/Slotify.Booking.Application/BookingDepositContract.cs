using OperationResult;
using Slotify.Booking.Contracts;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

internal sealed class BookingDepositContract(
    IReservationRepository reservations,
    IBookingTransactions transactions,
    IBookingUnitOfWork unitOfWork,
    BookingMetrics metrics) : IBookingDepositContract
{
    public const string GetDepositInfoOperation = "get_deposit_info";

    public const string ConfirmPaidOperation = "confirm_paid";

    public async Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken)
    {
        var reservation = await reservations.GetByIdAsync(bookingId, cancellationToken);
        if (reservation is null || reservation.ClientId != clientId)
        {
            metrics.ContractCalled(GetDepositInfoOperation, "not_found");
            return DepositInfoResult.NotFound;
        }

        var status = ToContract(reservation.Status);
        var expiresAt = reservation.Status == ReservationStatus.Pending ? reservation.ExpiresAt : null;
        metrics.ContractCalled(GetDepositInfoOperation, "found");
        return DepositInfoResult.Found(new DepositInfo(reservation.PriceInCents, status, expiresAt));
    }

    public async Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            async ct =>
            {
                var reservation = await reservations.GetForUpdateAsync(bookingId, ct);
                if (reservation is null)
                {
                    return Result.Error<ConfirmPaidResult>(BookingErrors.BookingNotFound);
                }

                return await ConfirmAsync(reservation, paidAt, ct);
            },
            null,
            cancellationToken);

        if (!result.TryGetValue(out var outcome))
        {
            metrics.ContractCalled(ConfirmPaidOperation, "error");
            throw new InvalidOperationException($"Booking {bookingId} could not be confirmed as paid.", result.Exception);
        }

        metrics.ContractCalled(ConfirmPaidOperation, OutcomeName(outcome));
        return outcome;
    }

    private async Task<Result<ConfirmPaidResult>> ConfirmAsync(Reservation reservation, DateTimeOffset paidAt, CancellationToken cancellationToken)
    {
        switch (reservation.Status)
        {
            case ReservationStatus.Confirmed:
                return Result.Success(ConfirmPaidResult.AlreadyConfirmed);
            case ReservationStatus.Pending:
                break;
            default:
                return Result.Success(ConfirmPaidResult.NotPending);
        }

        var tooLate = false;
        var transition = reservation.Confirm(paidAt);
        if (!transition.IsSuccess)
        {
            tooLate = true;
            transition = reservation.Expire(paidAt);
        }

        if (!transition.IsSuccess)
        {
            return Result.Error<ConfirmPaidResult>(transition.Exception!);
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<ConfirmPaidResult>(saved.Exception!);
        }

        return Result.Success(tooLate ? ConfirmPaidResult.TooLate : ConfirmPaidResult.Confirmed);
    }

    private static DepositBookingStatus ToContract(ReservationStatus status) =>
        status switch
        {
            ReservationStatus.Pending => DepositBookingStatus.Pending,
            ReservationStatus.Confirmed => DepositBookingStatus.Confirmed,
            ReservationStatus.Cancelled => DepositBookingStatus.Cancelled,
            ReservationStatus.Expired => DepositBookingStatus.Expired,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown reservation status."),
        };

    private static string OutcomeName(ConfirmPaidResult outcome) =>
        outcome switch
        {
            ConfirmPaidResult.Confirmed => "confirmed",
            ConfirmPaidResult.AlreadyConfirmed => "already_confirmed",
            ConfirmPaidResult.TooLate => "too_late",
            ConfirmPaidResult.NotPending => "not_pending",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown confirm outcome."),
        };
}
