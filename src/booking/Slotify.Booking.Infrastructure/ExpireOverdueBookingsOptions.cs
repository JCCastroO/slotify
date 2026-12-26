namespace Slotify.Booking.Infrastructure;

internal sealed class ExpireOverdueBookingsOptions
{
    public const string SectionName = "Booking:ExpiryJob";

    public bool Enabled { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    public bool IsValid => Interval >= TimeSpan.FromSeconds(1) && Interval <= TimeSpan.FromDays(1);
}
