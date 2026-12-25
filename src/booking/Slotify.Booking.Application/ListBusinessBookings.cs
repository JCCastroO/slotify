using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record ListBusinessBookings(Guid BusinessId, Guid OwnerId, string? From, string? To, Guid? ProfessionalId)
    : IRequest<Result<IReadOnlyList<BookingDetails>>>;

internal sealed class ListBusinessBookingsHandler(
    IReservationRepository reservations,
    IBusinessOwnership ownership,
    BookingMetrics metrics,
    ILogger<ListBusinessBookingsHandler> logger) : IRequestHandler<ListBusinessBookings, Result<IReadOnlyList<BookingDetails>>>
{
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);

    public async Task<Result<IReadOnlyList<BookingDetails>>> Handle(ListBusinessBookings request, CancellationToken cancellationToken)
    {
        if (!await ownership.IsOwnerOfAsync(request.BusinessId, request.OwnerId, cancellationToken))
        {
            return Fail("business_not_found", BookingErrors.BusinessNotFound);
        }

        if (BookingRange.Validate(request.From, request.To, MaxRange, out var from, out var to) is { } invalid)
        {
            return Fail(BookingRange.Outcome(invalid), invalid);
        }

        var found = await reservations.ListByBusinessAsync(request.BusinessId, request.ProfessionalId, from, to, cancellationToken);
        metrics.BusinessBookingsListed("success");
        logger.LogInformation("Listed {BookingCount} business bookings", found.Count);
        return Result.Success<IReadOnlyList<BookingDetails>>([.. found.Select(BookingDetails.From)]);
    }

    private Result<IReadOnlyList<BookingDetails>> Fail(string outcome, BookingException error)
    {
        metrics.BusinessBookingsListed(outcome);
        logger.LogInformation("Business booking list rejected: {ErrorCode}", error.Code);
        return Result.Error<IReadOnlyList<BookingDetails>>(error);
    }
}
