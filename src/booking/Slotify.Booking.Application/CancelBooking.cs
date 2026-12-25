using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record CancelBooking(Guid BookingId, Guid UserId) : IRequest<Result>;

internal sealed class CancelBookingHandler(
    IReservationRepository reservations,
    IBusinessOwnership ownership,
    IBookingTransactions transactions,
    IBookingUnitOfWork unitOfWork,
    TimeProvider time,
    BookingMetrics metrics,
    ILogger<CancelBookingHandler> logger) : IRequestHandler<CancelBooking, Result>
{
    public async Task<Result> Handle(CancelBooking request, CancellationToken cancellationToken)
    {
        var booking = await reservations.GetByIdAsync(request.BookingId, cancellationToken);
        var actor = booking is null ? null : await ResolveActorAsync(booking, request.UserId, cancellationToken);
        if (booking is null || actor is null)
        {
            return NotFound();
        }

        var locked = true;
        ReservationStatus? transitionedFrom = null;
        var result = await transactions.ExecuteAsync(
            async ct =>
            {
                locked = true;
                var reservation = await reservations.GetForUpdateAsync(request.BookingId, ct);
                if (reservation is null)
                {
                    locked = false;
                    return Result.Error<bool>(BookingErrors.BookingNotFound);
                }

                var from = reservation.Status;
                var alreadyCancelled = from == ReservationStatus.Cancelled;
                var cancelled = reservation.Cancel(request.UserId, actor.Value, time.GetUtcNow());
                if (!cancelled.IsSuccess)
                {
                    return Result.Error<bool>(cancelled.Exception!);
                }

                if (alreadyCancelled)
                {
                    return Result.Success(false);
                }

                var saved = await unitOfWork.SaveChangesAsync(ct);
                if (!saved.IsSuccess)
                {
                    return Result.Error<bool>(saved.Exception!);
                }

                transitionedFrom = from;
                return Result.Success(true);
            },
            null,
            cancellationToken);

        if (result.TryGetValue(out var changed))
        {
            var outcome = changed ? "cancelled" : "unchanged";
            if (transitionedFrom is { } previous)
            {
                metrics.BookingTransitioned(previous, ReservationStatus.Cancelled);
            }

            metrics.BookingCancelled(outcome, actor.Value);
            logger.LogInformation("Booking {BookingId} cancel finished: {Outcome}", request.BookingId, outcome);
            return Result.Success();
        }

        var error = result.Exception!;
        var failure = ReferenceEquals(error, BookingErrors.BookingNotFound) ? "not_found" : error is BookingException exception ? exception.Code.Split('.')[^1] : "error";
        metrics.BookingCancelled(failure, locked ? actor : null);
        logger.LogInformation("Booking {BookingId} not cancelled: {Outcome}", request.BookingId, failure);
        return Result.Error(error);
    }

    private async Task<BookingActor?> ResolveActorAsync(Reservation booking, Guid userId, CancellationToken cancellationToken)
    {
        if (await ownership.IsOwnerOfAsync(booking.BusinessId, userId, cancellationToken))
        {
            return BookingActor.Owner;
        }

        return booking.ClientId == userId ? BookingActor.Client : null;
    }

    private Result NotFound()
    {
        metrics.BookingCancelled("not_found", null);
        logger.LogInformation("Booking not cancelled: {ErrorCode}", BookingErrors.BookingNotFound.Code);
        return Result.Error(BookingErrors.BookingNotFound);
    }
}
