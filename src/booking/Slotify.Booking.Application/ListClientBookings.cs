using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

public sealed record ListClientBookings(Guid ClientId, string? From, string? To)
    : IRequest<Result<IReadOnlyList<BookingDetails>>>;

internal sealed class ListClientBookingsHandler(
    IReservationRepository reservations,
    BookingMetrics metrics,
    ILogger<ListClientBookingsHandler> logger) : IRequestHandler<ListClientBookings, Result<IReadOnlyList<BookingDetails>>>
{
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(90);

    public async Task<Result<IReadOnlyList<BookingDetails>>> Handle(ListClientBookings request, CancellationToken cancellationToken)
    {
        if (!OffsetTimestamp.TryParse(request.From, out var from) || !OffsetTimestamp.TryParse(request.To, out var to))
        {
            return Fail("invalid_range", BookingErrors.InvalidRange);
        }

        if (to <= from)
        {
            return Fail("invalid_range", BookingErrors.RangeNotAscending);
        }

        if (to - from > MaxRange)
        {
            return Fail("range_too_long", BookingErrors.RangeTooLong);
        }

        var found = await reservations.ListByClientAsync(request.ClientId, from, to, cancellationToken);
        metrics.BookingsListed("success");
        logger.LogInformation("Listed {BookingCount} bookings", found.Count);
        return Result.Success<IReadOnlyList<BookingDetails>>([.. found.Select(BookingDetails.From)]);
    }

    private Result<IReadOnlyList<BookingDetails>> Fail(string outcome, BookingException error)
    {
        metrics.BookingsListed(outcome);
        logger.LogInformation("Booking list rejected: {ErrorCode}", error.Code);
        return Result.Error<IReadOnlyList<BookingDetails>>(error);
    }
}
