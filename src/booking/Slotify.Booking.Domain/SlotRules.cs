namespace Slotify.Booking.Domain;

public static class SlotRules
{
    public const int HorizonDays = 60;

    public static readonly TimeSpan GridStep = TimeSpan.FromMinutes(15);
}
