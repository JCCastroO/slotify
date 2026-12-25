using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure;

namespace Slotify.Booking.Tests;

public class BookingMetricsTests
{
    [Fact]
    public void Meter_is_named_Slotify_Booking_and_created_through_the_meter_factory()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddBookingModule();
        using var host = builder.Build();
        var meterFactory = host.Services.GetRequiredService<IMeterFactory>();
        var measurements = new List<(string Instrument, long Value, string? Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, meterFactory))
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, tags.ToArray().Where(tag => tag.Key == "outcome").Select(tag => (string?)tag.Value).SingleOrDefault())));
        listener.Start();

        var metrics = host.Services.GetRequiredService<BookingMetrics>();
        metrics.BookingCreated("success");

        Assert.Equal("Slotify.Booking", BookingMetrics.MeterName);
        Assert.Equal([("slotify.booking.bookings_created", 1L, "success")], measurements);
    }
}
