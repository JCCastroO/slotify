using System.Diagnostics.Metrics;

namespace Slotify.Booking.Application;

internal sealed class BookingMetrics
{
    public const string MeterName = "Slotify.Booking";

    public const string BookingsCreatedName = "slotify.booking.bookings_created";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> bookingsCreated;

    public BookingMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        bookingsCreated = meter.CreateCounter<long>(
            BookingsCreatedName,
            unit: "{booking}",
            description: "Booking creation attempts by outcome");
    }

    public void BookingCreated(string outcome) =>
        bookingsCreated.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
}
