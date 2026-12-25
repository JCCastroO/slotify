using System.Diagnostics.Metrics;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

internal sealed class BookingMetrics : IBookingDeadlockRetryRecorder
{
    public const string MeterName = "Slotify.Booking";

    public const string BookingsCreatedName = "slotify.booking.bookings_created";

    public const string SlotSearchesName = "slotify.booking.slot_searches";

    public const string BookingsCancelledName = "slotify.booking.bookings_cancelled";

    public const string BookingsRescheduledName = "slotify.booking.bookings_rescheduled";

    public const string BookingsExpiredName = "slotify.booking.bookings_expired";

    public const string SourceTag = "source";

    public const string InlineExpirySource = "inline";

    public const string JobExpirySource = "job";

    public const string BookingTransitionsName = "slotify.booking.booking_transitions";

    public const string FromTag = "from";

    public const string ToTag = "to";

    public const string BookingsReadName = "slotify.booking.bookings_read";

    public const string BookingListsName = "slotify.booking.booking_lists";

    public const string BusinessBookingListsName = "slotify.booking.business_booking_lists";

    public const string DeadlockRetriesName = "slotify.booking.deadlock_retries";

    public const string IdempotencyKeysDeletedName = "slotify.booking.idempotency_keys_deleted";

    public const string ContractCallsName = "slotify.booking.contract_calls";

    public const string OperationTag = "operation";

    public const string OutcomeTag = "outcome";

    public const string StatusTag = "status";

    public const string ActorTag = "actor";

    private readonly Counter<long> bookingsCreated;

    private readonly Counter<long> bookingsCancelled;

    private readonly Counter<long> bookingsRescheduled;

    private readonly Counter<long> slotSearches;

    private readonly Counter<long> bookingsExpired;

    private readonly Counter<long> bookingTransitions;

    private readonly Counter<long> bookingsRead;

    private readonly Counter<long> bookingLists;

    private readonly Counter<long> businessBookingLists;

    private readonly Counter<long> deadlockRetries;

    private readonly Counter<long> idempotencyKeysDeleted;

    private readonly Counter<long> contractCalls;

    public BookingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        deadlockRetries = meter.CreateCounter<long>(
            DeadlockRetriesName,
            unit: "{retry}",
            description: "Booking transaction re-runs caused by a PostgreSQL deadlock (40P01)");
        idempotencyKeysDeleted = meter.CreateCounter<long>(
            IdempotencyKeysDeletedName,
            unit: "{key}",
            description: "Expired idempotency keys deleted by the cleanup job");
        contractCalls = meter.CreateCounter<long>(
            ContractCallsName,
            unit: "{call}",
            description: "Calls other modules make to the booking contracts, by operation and outcome");
        bookingsCreated = meter.CreateCounter<long>(
            BookingsCreatedName,
            unit: "{booking}",
            description: "Booking creation attempts by outcome and, when a booking is returned, its status");
        bookingsCancelled = meter.CreateCounter<long>(
            BookingsCancelledName,
            unit: "{booking}",
            description: "Booking cancellation attempts by outcome and actor");
        bookingsRescheduled = meter.CreateCounter<long>(
            BookingsRescheduledName,
            unit: "{booking}",
            description: "Booking reschedule attempts by outcome and actor");
        slotSearches = meter.CreateCounter<long>(
            SlotSearchesName,
            unit: "{search}",
            description: "Available slot searches by outcome");
        bookingsExpired = meter.CreateCounter<long>(
            BookingsExpiredName,
            unit: "{booking}",
            description: "Pending bookings expired, by source (inline or job)");
        bookingTransitions = meter.CreateCounter<long>(
            BookingTransitionsName,
            unit: "{transition}",
            description: "Booking status changes by previous and new status");
        bookingsRead = meter.CreateCounter<long>(
            BookingsReadName,
            unit: "{read}",
            description: "Booking reads by id by outcome");
        bookingLists = meter.CreateCounter<long>(
            BookingListsName,
            unit: "{list}",
            description: "Client booking list reads by outcome");
        businessBookingLists = meter.CreateCounter<long>(
            BusinessBookingListsName,
            unit: "{list}",
            description: "Owner business booking list reads by outcome");
    }

    public void IdempotencyKeysRemoved(long count) => idempotencyKeysDeleted.Add(count);

    public void DeadlockRetried() => deadlockRetries.Add(1);

    public void ContractCalled(string operation, string outcome) =>
        contractCalls.Add(
            1,
            new KeyValuePair<string, object?>(OperationTag, operation),
            new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void BookingsExpired(string source, long count)
    {
        if (count > 0)
        {
            bookingsExpired.Add(count, new KeyValuePair<string, object?>(SourceTag, source));
        }
    }

    public void BookingTransitioned(ReservationStatus from, ReservationStatus to) =>
        bookingTransitions.Add(
            1,
            new KeyValuePair<string, object?>(FromTag, StatusName(from)),
            new KeyValuePair<string, object?>(ToTag, StatusName(to)));

    public void BookingRead(string outcome) =>
        bookingsRead.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void BookingsListed(string outcome) =>
        bookingLists.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void BusinessBookingsListed(string outcome) =>
        businessBookingLists.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void BookingCreated(string outcome, string? status = null)
    {
        if (status is null)
        {
            bookingsCreated.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
            return;
        }

        bookingsCreated.Add(
            1,
            new KeyValuePair<string, object?>(OutcomeTag, outcome),
            new KeyValuePair<string, object?>(StatusTag, status));
    }

    public void BookingCancelled(string outcome, BookingActor? actor)
    {
        if (actor is null)
        {
            bookingsCancelled.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
            return;
        }

        bookingsCancelled.Add(
            1,
            new KeyValuePair<string, object?>(OutcomeTag, outcome),
            new KeyValuePair<string, object?>(ActorTag, ActorName(actor.Value)));
    }

    public void BookingRescheduled(string outcome, BookingActor? actor)
    {
        if (actor is null)
        {
            bookingsRescheduled.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
            return;
        }

        bookingsRescheduled.Add(
            1,
            new KeyValuePair<string, object?>(OutcomeTag, outcome),
            new KeyValuePair<string, object?>(ActorTag, ActorName(actor.Value)));
    }

    private static string StatusName(ReservationStatus status) => status.ToString().ToLowerInvariant();

    private static string ActorName(BookingActor actor) =>
        actor switch
        {
            BookingActor.Owner => "owner",
            BookingActor.Client => "client",
            _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, "Unknown booking actor."),
        };

    public void SlotSearched(SlotSearchOutcome outcome) =>
        slotSearches.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            SlotSearchOutcome.Success => "success",
            SlotSearchOutcome.InvalidDate => "invalid_date",
            SlotSearchOutcome.ServiceNotFound => "service_not_found",
            SlotSearchOutcome.ProfessionalNotFound => "professional_not_found",
            _ => "unknown_time_zone",
        }));
}

internal enum SlotSearchOutcome
{
    Success,
    InvalidDate,
    ServiceNotFound,
    ProfessionalNotFound,
    UnknownTimeZone,
}
