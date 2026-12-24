namespace Slotify.Booking.Domain;

public static class BookingErrors
{
    public static BookingException SlotUnavailable { get; } =
        new("booking.conflict.slot_unavailable", "The requested time slot is no longer available.");

    public static BookingException BookingNotActive { get; } =
        new("booking.conflict.booking_not_active", "The booking is no longer active.");

    public static BookingException UnknownTimeZone { get; } =
        new("booking.slots.unknown_time_zone", "The business time zone is not known.");
}
