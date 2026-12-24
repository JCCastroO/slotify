namespace Slotify.Booking.Domain;

public static class ReservationStatuses
{
    public static IReadOnlyList<ReservationStatus> Active { get; } =
        [ReservationStatus.Pending, ReservationStatus.Confirmed];
}
