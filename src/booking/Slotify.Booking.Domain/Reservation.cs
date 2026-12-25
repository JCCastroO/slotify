using OperationResult;

namespace Slotify.Booking.Domain;

public sealed class Reservation
{
    public static readonly TimeSpan PaymentWindow = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan ClientChangeWindow = TimeSpan.FromHours(2);

    private Reservation()
    {
        ServiceName = null!;
        Currency = null!;
    }

    private Reservation(
        Guid id,
        Guid businessId,
        Guid professionalId,
        Guid serviceId,
        Guid clientId,
        DateTimeOffset startsAt,
        BookedService service,
        DateTimeOffset createdAt)
    {
        Id = id;
        BusinessId = businessId;
        ProfessionalId = professionalId;
        ServiceId = serviceId;
        ClientId = clientId;
        StartsAt = startsAt;
        EndsAt = startsAt.AddMinutes(service.DurationMinutes);
        ServiceName = service.Name;
        DurationMinutes = service.DurationMinutes;
        PriceInCents = service.PriceInCents;
        Currency = service.Currency;
        Version = 1;
        CreatedAt = createdAt;
        if (service.PriceInCents > 0)
        {
            Status = ReservationStatus.Pending;
            ExpiresAt = createdAt + PaymentWindow;
        }
        else
        {
            Status = ReservationStatus.Confirmed;
        }
    }

    public Guid Id { get; private set; }

    public Guid BusinessId { get; private set; }

    public Guid ProfessionalId { get; private set; }

    public Guid ServiceId { get; private set; }

    public Guid ClientId { get; private set; }

    public DateTimeOffset StartsAt { get; private set; }

    public DateTimeOffset EndsAt { get; private set; }

    public string ServiceName { get; private set; }

    public int DurationMinutes { get; private set; }

    public int PriceInCents { get; private set; }

    public string Currency { get; private set; }

    public ReservationStatus Status { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public static Reservation Create(
        Guid businessId,
        Guid professionalId,
        Guid serviceId,
        Guid clientId,
        DateTimeOffset startsAt,
        BookedService service,
        DateTimeOffset createdAt)
    {
        ThrowIfEmpty(businessId, nameof(businessId));
        ThrowIfEmpty(professionalId, nameof(professionalId));
        ThrowIfEmpty(serviceId, nameof(serviceId));
        ThrowIfEmpty(clientId, nameof(clientId));
        ArgumentNullException.ThrowIfNull(service);

        return new Reservation(
            Guid.CreateVersion7(),
            businessId,
            professionalId,
            serviceId,
            clientId,
            startsAt.ToUniversalTime(),
            service,
            createdAt.ToUniversalTime());
    }

    public Result Confirm(DateTimeOffset paidAt)
    {
        if (Status != ReservationStatus.Pending)
        {
            return Result.Error(BookingErrors.BookingNotActive);
        }

        if (paidAt > ExpiresAt)
        {
            return Result.Error(BookingErrors.PaymentTooLate);
        }

        Status = ReservationStatus.Confirmed;
        Version++;
        return Result.Success();
    }

    public Result Expire(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            return Result.Error(BookingErrors.BookingNotActive);
        }

        if (now < ExpiresAt)
        {
            return Result.Error(BookingErrors.BookingNotExpired);
        }

        Status = ReservationStatus.Expired;
        Version++;
        return Result.Success();
    }

    public Result Cancel(Guid cancelledBy, BookingActor actor, DateTimeOffset now)
    {
        ThrowIfEmpty(cancelledBy, nameof(cancelledBy));

        switch (Status)
        {
            case ReservationStatus.Cancelled:
                return Result.Success();
            case ReservationStatus.Expired:
                return Result.Error(BookingErrors.BookingNotActive);
        }

        var allowed = CheckChangeAllowed(actor, now, applyWindow: Status == ReservationStatus.Confirmed);
        if (!allowed.IsSuccess)
        {
            return allowed;
        }

        Status = ReservationStatus.Cancelled;
        CancelledAt = now.ToUniversalTime();
        CancelledBy = cancelledBy;
        Version++;
        return Result.Success();
    }

    public Result Reschedule(BookingActor actor, DateTimeOffset newStartsAt, Guid? newProfessionalId, DateTimeOffset now)
    {
        if (newProfessionalId == Guid.Empty)
        {
            throw new ArgumentException("The id must not be empty.", nameof(newProfessionalId));
        }

        if (Status != ReservationStatus.Confirmed)
        {
            return Result.Error(BookingErrors.BookingNotActive);
        }

        var startsAt = newStartsAt.ToUniversalTime();
        var professionalId = newProfessionalId ?? ProfessionalId;
        if (startsAt == StartsAt && professionalId == ProfessionalId)
        {
            return Result.Success();
        }

        var allowed = CheckChangeAllowed(actor, now, applyWindow: true);
        if (!allowed.IsSuccess)
        {
            return allowed;
        }

        StartsAt = startsAt;
        EndsAt = startsAt.AddMinutes(DurationMinutes);
        ProfessionalId = professionalId;
        Version++;
        return Result.Success();
    }

    private Result CheckChangeAllowed(BookingActor actor, DateTimeOffset now, bool applyWindow)
    {
        if (now >= StartsAt)
        {
            return Result.Error(BookingErrors.BookingAlreadyStarted);
        }

        if (applyWindow && actor == BookingActor.Client && now > StartsAt - ClientChangeWindow)
        {
            return Result.Error(BookingErrors.ChangeWindowClosed);
        }

        return Result.Success();
    }

    private static void ThrowIfEmpty(Guid id, string name)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("The id must not be empty.", name);
        }
    }
}
