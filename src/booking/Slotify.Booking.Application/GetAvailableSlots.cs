using System.Globalization;
using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Domain;
using Slotify.Catalog.Contracts;

namespace Slotify.Booking.Application;

public sealed record GetAvailableSlots(Guid BusinessId, Guid ServiceId, Guid? ProfessionalId, string? Date)
    : IRequest<Result<AvailableSlots>>;

public sealed record AvailableSlots(DateOnly Date, string TimeZoneId, IReadOnlyList<Slot> Slots);

internal sealed class GetAvailableSlotsHandler(
    ISchedulingReadContract scheduling,
    IReservationRepository reservations,
    TimeProvider time,
    BookingMetrics metrics,
    ILogger<GetAvailableSlotsHandler> logger) : IRequestHandler<GetAvailableSlots, Result<AvailableSlots>>
{
    private const string DateFormat = "yyyy-MM-dd";

    public async Task<Result<AvailableSlots>> Handle(GetAvailableSlots request, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(request.Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return Fail(SlotSearchOutcome.InvalidDate, BookingErrors.InvalidDate);
        }

        var read = await scheduling.GetSchedulingDataAsync(
            new SchedulingQuery(request.BusinessId, request.ServiceId, request.ProfessionalId, date, date),
            cancellationToken);
        if (read.Data is not { } data)
        {
            return read.Status switch
            {
                SchedulingReadStatus.InvalidRange => Fail(SlotSearchOutcome.InvalidDate, BookingErrors.InvalidDate),
                SchedulingReadStatus.BusinessNotFound
                    or SchedulingReadStatus.ServiceNotFound
                    or SchedulingReadStatus.ServiceInactive =>
                    Fail(SlotSearchOutcome.ServiceNotFound, BookingErrors.ServiceNotFound),
                _ => Fail(SlotSearchOutcome.ProfessionalNotFound, BookingErrors.ProfessionalNotFound),
            };
        }

        var days = data.Professionals.Select(professional => ToDay(professional, date)).ToArray();
        var busy = days.Length == 0
            ? []
            : await reservations.ListBusyPeriodsAsync(
                days.Select(day => day.ProfessionalId).ToArray(),
                new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1),
                new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(2),
                cancellationToken);

        var calculated = SlotCalculator.Calculate(
            date,
            data.TimeZoneId,
            days,
            busy,
            TimeSpan.FromMinutes(data.Service.DurationMinutes),
            time.GetUtcNow());
        if (!calculated.TryGetValue(out var slots))
        {
            logger.LogError(
                "Slots not calculated for business {BusinessId}: {ErrorCode}",
                request.BusinessId,
                BookingErrors.UnknownTimeZone.Code);
            return Fail(SlotSearchOutcome.UnknownTimeZone, BookingErrors.UnknownTimeZone);
        }

        metrics.SlotSearched(SlotSearchOutcome.Success);
        logger.LogInformation(
            "Found {SlotCount} slots for service {ServiceId} on {Date}",
            slots.Count,
            request.ServiceId,
            date);
        return Result.Success(new AvailableSlots(date, data.TimeZoneId, slots));
    }

    private static ProfessionalDay ToDay(ProfessionalSchedule professional, DateOnly date) =>
        new(
            professional.Id,
            professional.WorkingIntervals
                .Where(interval => interval.Day == date.DayOfWeek)
                .Select(interval => new Domain.WorkingInterval(interval.Start, interval.End))
                .ToArray(),
            professional.DaysOff.Any(off => off.Start <= date && date <= off.End));

    private Result<AvailableSlots> Fail(SlotSearchOutcome outcome, BookingException error)
    {
        metrics.SlotSearched(outcome);
        logger.LogInformation("Slots not found: {ErrorCode}", error.Code);
        return Result.Error<AvailableSlots>(error);
    }
}
