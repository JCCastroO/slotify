using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record GetBooking(Guid BookingId, Guid UserId) : IRequest<Result<BookingDetails>>;

public sealed record BookingDetails(
    Guid Id,
    Guid BusinessId,
    Guid ProfessionalId,
    Guid ServiceId,
    Guid ClientId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    string ServiceName,
    int DurationMinutes,
    int PriceInCents,
    string Currency,
    string Status)
{
    internal static BookingDetails From(Reservation reservation) => new(
        reservation.Id,
        reservation.BusinessId,
        reservation.ProfessionalId,
        reservation.ServiceId,
        reservation.ClientId,
        reservation.StartsAt,
        reservation.EndsAt,
        reservation.ServiceName,
        reservation.DurationMinutes,
        reservation.PriceInCents,
        reservation.Currency,
        reservation.Status.ToString().ToLowerInvariant());
}

internal sealed class GetBookingHandler(
    IReservationRepository reservations,
    IBusinessOwnership ownership,
    BookingMetrics metrics,
    ILogger<GetBookingHandler> logger) : IRequestHandler<GetBooking, Result<BookingDetails>>
{
    public async Task<Result<BookingDetails>> Handle(GetBooking request, CancellationToken cancellationToken)
    {
        var reservation = await reservations.GetByIdAsync(request.BookingId, cancellationToken);
        if (reservation is null || !await CanSeeAsync(reservation, request.UserId, cancellationToken))
        {
            metrics.BookingRead("not_found");
            logger.LogInformation("Booking not found: {ErrorCode}", BookingErrors.BookingNotFound.Code);
            return Result.Error<BookingDetails>(BookingErrors.BookingNotFound);
        }

        metrics.BookingRead("success");
        return Result.Success(BookingDetails.From(reservation));
    }

    private async Task<bool> CanSeeAsync(Reservation reservation, Guid userId, CancellationToken cancellationToken) =>
        reservation.ClientId == userId
        || await ownership.IsOwnerOfAsync(reservation.BusinessId, userId, cancellationToken);
}
