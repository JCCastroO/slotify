namespace Slotify.Booking.Domain;

public static class BookingErrors
{
    public static BookingException SlotUnavailable { get; } =
        new("booking.conflict.slot_unavailable", "The requested time slot is no longer available.");

    public static BookingException BookingNotActive { get; } =
        new("booking.conflict.booking_not_active", "The booking is no longer active.");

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
}
