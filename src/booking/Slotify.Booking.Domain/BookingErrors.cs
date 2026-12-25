namespace Slotify.Booking.Domain;

public static class BookingErrors
{
    public static BookingException SlotUnavailable { get; } =
        new("booking.conflict.slot_unavailable", "The requested time slot is no longer available.");

    public static BookingException BookingNotActive { get; } =
        new("booking.conflict.booking_not_active", "The booking is no longer active.");

    public static BookingException PaymentTooLate { get; } =
        new("booking.conflict.payment_too_late", "The payment arrived after the booking expired.");

    public static BookingException BookingNotExpired { get; } =
        new("booking.conflict.booking_not_expired", "The booking has not reached its expiry time.");

    public static BookingException ChangeWindowClosed { get; } =
        new("booking.business.change_window_closed", "A client can change a booking only until 2 hours before it starts.");

    public static BookingException BookingAlreadyStarted { get; } =
        new("booking.business.booking_already_started", "The booking has already started.");

    public static BookingException UnknownTimeZone { get; } =
        new("booking.slots.unknown_time_zone", "The business time zone is not known.");

    public static BookingException InvalidDate { get; } = new(
        "booking.validation.invalid_date",
        "The date is not valid.",
        new Dictionary<string, string[]> { ["date"] = ["The date must be a real date in the format yyyy-MM-dd."] });

    public static BookingException ServiceNotFound { get; } =
        new("booking.not_found.service", "The service was not found.");

    public static BookingException ProfessionalNotFound { get; } =
        new("booking.not_found.professional", "The professional was not found.");

    public static BookingException BusinessNotFound { get; } =
        new("booking.not_found.business", "The business was not found.");

    public static BookingException BookingNotFound { get; } =
        new("booking.not_found.booking", "The booking was not found.");

    public static BookingException InvalidRequest { get; } = new(
        "booking.validation.invalid_request",
        "The request is not valid.",
        new Dictionary<string, string[]> { ["request"] = ["The business, service and professional ids must not be empty."] });

    public static BookingException InvalidStartsAt { get; } = new(
        "booking.validation.invalid_starts_at",
        "The start time is not valid.",
        new Dictionary<string, string[]> { ["startsAt"] = ["The start time must be an ISO 8601 date and time with an offset."] });

    public static BookingException InvalidRange { get; } = new(
        "booking.validation.invalid_range",
        "The date range is not valid.",
        new Dictionary<string, string[]> { ["range"] = ["from and to are required and must be ISO 8601 dates and times with an offset."] });

    public static BookingException RangeNotAscending { get; } = new(
        "booking.validation.invalid_range",
        "The date range is not valid.",
        new Dictionary<string, string[]> { ["range"] = ["to must be after from."] });

    public static BookingException RangeTooLong(int maxDays) => new(
        "booking.validation.range_too_long",
        "The date range is too long.",
        new Dictionary<string, string[]> { ["range"] = [$"The range between from and to must not be longer than {maxDays} days."] });

    public static BookingException ItemInactive { get; } =
        new("booking.conflict.item_inactive", "The service or the professional is inactive.");

    public static BookingException SlotTaken { get; } =
        new("booking.conflict.slot_taken", "The requested time slot is already booked.");

    public static BookingException IdempotencyKeyReused { get; } =
        new("booking.conflict.idempotency_key_reused", "The idempotency key was already used with a different request.");

    public static BookingException IdempotencyKeyRequired { get; } = new(
        "booking.validation.idempotency_key_required",
        "The Idempotency-Key header is required and not valid.",
        new Dictionary<string, string[]> { ["Idempotency-Key"] = ["Send exactly one Idempotency-Key header of 1 to 100 visible ASCII characters (0x21 to 0x7E)."] });

    public static BookingException SlotNotOffered { get; } =
        new("booking.business.slot_not_offered", "The requested time is not offered.");

    public static BookingException ServiceNotOffered { get; } =
        new("booking.business.service_not_offered", "The professional does not offer this service.");

    public static BookingException BusinessTimeZoneUnknown { get; } =
        new("booking.business.unknown_time_zone", "The business time zone is not known.");
}
