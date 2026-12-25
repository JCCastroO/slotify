using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record CreateBooking(Guid BusinessId, Guid ClientId, Guid ServiceId, Guid ProfessionalId, string? StartsAt, string? IdempotencyKey)
    : IRequest<Result<CreatedBooking>>;

public sealed record CreatedBooking(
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
    string Status,
    DateTimeOffset? ExpiresAt);

internal sealed class CreateBookingHandler(
    ISchedulingReadContract scheduling,
    IReservationRepository reservations,
    IBookingTransactions transactions,
    IIdempotencyKeys idempotencyKeys,
    IBookingUnitOfWork unitOfWork,
    TimeProvider time,
    BookingMetrics metrics,
    ILogger<CreateBookingHandler> logger) : IRequestHandler<CreateBooking, Result<CreatedBooking>>
{
    private const string ConstraintRejectedOutcome = "constraint_rejected";

    public async Task<Result<CreatedBooking>> Handle(CreateBooking request, CancellationToken cancellationToken)
    {
        if (!IdempotencyKeyFormat.IsValid(request.IdempotencyKey))
        {
            return Fail("idempotency_key_required", BookingErrors.IdempotencyKeyRequired);
        }

        var idempotencyKey = request.IdempotencyKey!;
        if (request.BusinessId == Guid.Empty || request.ServiceId == Guid.Empty
            || request.ProfessionalId == Guid.Empty || request.ClientId == Guid.Empty)
        {
            return Fail("invalid_request", BookingErrors.InvalidRequest);
        }

        if (!OffsetTimestamp.TryParse(request.StartsAt, out var startsAt))
        {
            return Fail("invalid_starts_at", BookingErrors.InvalidStartsAt);
        }

        var startsAtUtc = startsAt.ToUniversalTime();
        var utcDate = DateOnly.FromDateTime(startsAtUtc.UtcDateTime);
        var read = await scheduling.GetSchedulingDataAsync(
            new SchedulingQuery(
                request.BusinessId,
                request.ServiceId,
                request.ProfessionalId,
                utcDate.AddDays(-1),
                utcDate.AddDays(1)),
            cancellationToken);
        if (read.Data is not { } data)
        {
            return MapReadFailure(read.Status);
        }

        if (!SlotCalculator.TryGetLocalDate(data.TimeZoneId, startsAtUtc, out var localDate))
        {
            logger.LogError(
                "Booking not created for business {BusinessId}: {ErrorCode}",
                request.BusinessId,
                BookingErrors.BusinessTimeZoneUnknown.Code);
            return Fail("unknown_time_zone", BookingErrors.BusinessTimeZoneUnknown);
        }

        var now = time.GetUtcNow();
        var offered = SlotCalculator.Calculate(
            localDate,
            data.TimeZoneId,
            data.Professionals.Select(professional => professional.ToDay(localDate)).ToArray(),
            [],
            TimeSpan.FromMinutes(data.Service.DurationMinutes),
            now);
        if (!offered.TryGetValue(out var slots))
        {
            return Fail("unknown_time_zone", BookingErrors.BusinessTimeZoneUnknown);
        }

        var slot = slots.FirstOrDefault(candidate =>
            candidate.ProfessionalId == request.ProfessionalId && candidate.StartsAt == startsAtUtc);
        if (slot is null)
        {
            return Fail("slot_not_offered", BookingErrors.SlotNotOffered);
        }

        var reservation = Reservation.Create(
            request.BusinessId,
            request.ProfessionalId,
            request.ServiceId,
            request.ClientId,
            startsAtUtc,
            new BookedService(data.Service.Name, data.Service.DurationMinutes, data.Service.PriceInCents, data.Service.Currency),
            now);
        var created = ToCreated(reservation);
        var constraintRejected = false;
        var replayed = false;
        var expiredInline = 0;
        var requestHash = IdempotencyRequestHash.Compute(request.BusinessId, request.ServiceId, request.ProfessionalId, startsAtUtc);

        var result = await transactions.ExecuteAsync(
            async ct =>
            {
                constraintRejected = false;
                replayed = false;
                expiredInline = 0;
                if (!await idempotencyKeys.TryInsertAsync(request.ClientId, idempotencyKey, requestHash, ct))
                {
                    var entry = await idempotencyKeys.GetAsync(request.ClientId, idempotencyKey, ct)
                        ?? throw new InvalidOperationException("The idempotency key disappeared after a conflicting insert.");
                    if (!entry.RequestHash.AsSpan().SequenceEqual(requestHash))
                    {
                        return Result.Error<CreatedBooking>(BookingErrors.IdempotencyKeyReused);
                    }

                    replayed = true;
                    return Result.Success(entry.Response
                        ?? throw new InvalidOperationException("A committed idempotency key has no saved response."));
                }

                expiredInline = await reservations.ExpireOverduePendingAsync(
                    reservation.ProfessionalId,
                    reservation.StartsAt,
                    reservation.EndsAt,
                    null,
                    now,
                    ct);
                if (await reservations.HasActiveOverlapAsync(reservation.ProfessionalId, reservation.StartsAt, reservation.EndsAt, null, ct))
                {
                    return Result.Error<CreatedBooking>(BookingErrors.SlotTaken);
                }

                await reservations.LockProfessionalAsync(reservation.ProfessionalId, ct);
                reservations.Add(reservation);
                var saved = await unitOfWork.SaveChangesAsync(ct);
                constraintRejected = !saved.IsSuccess;
                if (!saved.IsSuccess)
                {
                    return Result.Error<CreatedBooking>(saved.Exception!);
                }

                await idempotencyKeys.SaveResponseAsync(request.ClientId, idempotencyKey, created, ct);
                return Result.Success(created);
            },
            null,
            cancellationToken);

        if (result.IsSuccess)
        {
            metrics.BookingsExpired(BookingMetrics.InlineExpirySource, expiredInline);
        }

        if (replayed && result.TryGetValue(out var replay))
        {
            metrics.BookingCreated("idempotent_replay", replay.Status);
            logger.LogInformation("Booking {BookingId} replayed from an idempotency key", replay.Id);
            return result;
        }

        if (!result.IsSuccess)
        {
            var outcome = constraintRejected
                ? ConstraintRejectedOutcome
                : result.Exception is BookingException failure ? failure.Code.Split('.')[^1] : "error";
            metrics.BookingCreated(outcome);
            logger.LogInformation("Booking not created: {Outcome}", outcome);
            return result;
        }

        metrics.BookingCreated("success", created.Status);
        logger.LogInformation(
            "Booking {BookingId} created for service {ServiceId} with professional {ProfessionalId}",
            created.Id,
            created.ServiceId,
            created.ProfessionalId);
        return result;
    }

    private static CreatedBooking ToCreated(Reservation reservation) =>
        new(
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
            reservation.Status.ToString().ToLowerInvariant(),
            reservation.ExpiresAt);

    private Result<CreatedBooking> MapReadFailure(SchedulingReadStatus status) =>
        status switch
        {
            SchedulingReadStatus.BusinessNotFound => Fail("business_not_found", BookingErrors.BusinessNotFound),
            SchedulingReadStatus.ServiceNotFound => Fail("service_not_found", BookingErrors.ServiceNotFound),
            SchedulingReadStatus.ProfessionalNotFound => Fail("professional_not_found", BookingErrors.ProfessionalNotFound),
            SchedulingReadStatus.ServiceInactive or SchedulingReadStatus.ProfessionalInactive =>
                Fail("item_inactive", BookingErrors.ItemInactive),
            SchedulingReadStatus.ProfessionalDoesNotOfferService =>
                Fail("service_not_offered", BookingErrors.ServiceNotOffered),
            _ => throw new InvalidOperationException($"Unexpected scheduling read status {status}."),
        };

    private Result<CreatedBooking> Fail(string outcome, BookingException error)
    {
        metrics.BookingCreated(outcome);
        logger.LogInformation("Booking not created: {ErrorCode}", error.Code);
        return Result.Error<CreatedBooking>(error);
    }
}
