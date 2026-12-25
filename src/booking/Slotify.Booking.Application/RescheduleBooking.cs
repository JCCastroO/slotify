using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record RescheduleBooking(Guid BookingId, Guid UserId, string? StartsAt, Guid? ProfessionalId)
    : IRequest<Result<BookingDetails>>;

internal sealed class RescheduleBookingHandler(
    ISchedulingReadContract scheduling,
    IReservationRepository reservations,
    IBusinessOwnership ownership,
    IBookingTransactions transactions,
    IBookingUnitOfWork unitOfWork,
    TimeProvider time,
    BookingMetrics metrics,
    ILogger<RescheduleBookingHandler> logger) : IRequestHandler<RescheduleBooking, Result<BookingDetails>>
{
    private sealed record Outcome(BookingDetails Booking, bool Moved);

    public async Task<Result<BookingDetails>> Handle(RescheduleBooking request, CancellationToken cancellationToken)
    {
        if (request.BookingId == Guid.Empty || request.UserId == Guid.Empty || request.ProfessionalId == Guid.Empty)
        {
            return Fail("invalid_request", BookingErrors.InvalidRequest, null);
        }

        if (!OffsetTimestamp.TryParse(request.StartsAt, out var startsAt))
        {
            return Fail("invalid_starts_at", BookingErrors.InvalidStartsAt, null);
        }

        var booking = await reservations.GetByIdAsync(request.BookingId, cancellationToken);
        var actor = booking is null ? null : await ResolveActorAsync(booking, request.UserId, cancellationToken);
        if (booking is null || actor is null)
        {
            return Fail("not_found", BookingErrors.BookingNotFound, null);
        }

        var startsAtUtc = startsAt.ToUniversalTime();
        var targetProfessionalId = request.ProfessionalId ?? booking.ProfessionalId;
        var utcDate = DateOnly.FromDateTime(startsAtUtc.UtcDateTime);
        var read = await scheduling.GetSchedulingDataAsync(
            new SchedulingQuery(
                booking.BusinessId,
                booking.ServiceId,
                targetProfessionalId,
                utcDate.AddDays(-1),
                utcDate.AddDays(1)),
            cancellationToken);
        if (read.Data is not { } data)
        {
            return MapReadFailure(read.Status, actor);
        }

        if (!SlotCalculator.TryGetLocalDate(data.TimeZoneId, startsAtUtc, out var localDate))
        {
            logger.LogError(
                "Booking {BookingId} not rescheduled for business {BusinessId}: {ErrorCode}",
                booking.Id,
                booking.BusinessId,
                BookingErrors.BusinessTimeZoneUnknown.Code);
            return Fail("unknown_time_zone", BookingErrors.BusinessTimeZoneUnknown, actor);
        }

        var offered = SlotCalculator.Calculate(
            localDate,
            data.TimeZoneId,
            data.Professionals.Select(professional => professional.ToDay(localDate)).ToArray(),
            [],
            TimeSpan.FromMinutes(booking.DurationMinutes),
            time.GetUtcNow());
        if (!offered.TryGetValue(out var slots))
        {
            return Fail("unknown_time_zone", BookingErrors.BusinessTimeZoneUnknown, actor);
        }

        if (!slots.Any(candidate => candidate.ProfessionalId == targetProfessionalId && candidate.StartsAt == startsAtUtc))
        {
            return Fail("slot_not_offered", BookingErrors.SlotNotOffered, actor);
        }

        var locked = true;
        var expiredInline = 0;
        var result = await transactions.ExecuteAsync(
            async ct =>
            {
                locked = true;
                expiredInline = 0;
                var reservation = await reservations.GetForUpdateAsync(request.BookingId, ct);
                if (reservation is null)
                {
                    locked = false;
                    return Result.Error<Outcome>(BookingErrors.BookingNotFound);
                }

                var versionBefore = reservation.Version;
                var changed = reservation.Reschedule(actor.Value, startsAtUtc, request.ProfessionalId, time.GetUtcNow());
                if (!changed.IsSuccess)
                {
                    return Result.Error<Outcome>(changed.Exception!);
                }

                if (reservation.Version == versionBefore)
                {
                    return Result.Success(new Outcome(BookingDetails.From(reservation), false));
                }

                expiredInline = await reservations.ExpireOverduePendingAsync(
                    reservation.ProfessionalId,
                    reservation.StartsAt,
                    reservation.EndsAt,
                    reservation.Id,
                    time.GetUtcNow(),
                    ct);
                if (await reservations.HasActiveOverlapAsync(
                        reservation.ProfessionalId,
                        reservation.StartsAt,
                        reservation.EndsAt,
                        reservation.Id,
                        ct))
                {
                    return Result.Error<Outcome>(BookingErrors.SlotTaken);
                }

                var saved = await unitOfWork.SaveChangesAsync(ct);
                return saved.IsSuccess
                    ? Result.Success(new Outcome(BookingDetails.From(reservation), true))
                    : Result.Error<Outcome>(saved.Exception!);
            },
            null,
            cancellationToken);

        if (result.TryGetValue(out var outcome))
        {
            metrics.BookingsExpired(BookingMetrics.InlineExpirySource, expiredInline);
            var label = outcome.Moved ? "rescheduled" : "unchanged";
            metrics.BookingRescheduled(label, actor.Value);
            logger.LogInformation("Booking {BookingId} reschedule finished: {Outcome}", request.BookingId, label);
            return Result.Success(outcome.Booking);
        }

        var error = result.Exception!;
        var failure = ReferenceEquals(error, BookingErrors.BookingNotFound)
            ? "not_found"
            : error is BookingException exception ? exception.Code.Split('.')[^1] : "error";
        metrics.BookingRescheduled(failure, locked ? actor : null);
        logger.LogInformation("Booking {BookingId} not rescheduled: {Outcome}", request.BookingId, failure);
        return Result.Error<BookingDetails>(error);
    }

    private async Task<BookingActor?> ResolveActorAsync(Reservation booking, Guid userId, CancellationToken cancellationToken)
    {
        if (await ownership.IsOwnerOfAsync(booking.BusinessId, userId, cancellationToken))
        {
            return BookingActor.Owner;
        }

        return booking.ClientId == userId ? BookingActor.Client : null;
    }

    private Result<BookingDetails> MapReadFailure(SchedulingReadStatus status, BookingActor? actor) =>
        status switch
        {
            SchedulingReadStatus.BusinessNotFound => Fail("business_not_found", BookingErrors.BusinessNotFound, actor),
            SchedulingReadStatus.ServiceNotFound => Fail("service_not_found", BookingErrors.ServiceNotFound, actor),
            SchedulingReadStatus.ProfessionalNotFound => Fail("professional_not_found", BookingErrors.ProfessionalNotFound, actor),
            SchedulingReadStatus.ServiceInactive or SchedulingReadStatus.ProfessionalInactive =>
                Fail("item_inactive", BookingErrors.ItemInactive, actor),
            SchedulingReadStatus.ProfessionalDoesNotOfferService =>
                Fail("service_not_offered", BookingErrors.ServiceNotOffered, actor),
            _ => throw new InvalidOperationException($"Unexpected scheduling read status {status}."),
        };

    private Result<BookingDetails> Fail(string outcome, BookingException error, BookingActor? actor)
    {
        metrics.BookingRescheduled(outcome, actor);
        logger.LogInformation("Booking not rescheduled: {ErrorCode}", error.Code);
        return Result.Error<BookingDetails>(error);
    }
}
