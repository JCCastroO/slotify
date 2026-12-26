using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Slotify.Payments.Application;
using Slotify.Payments.Infrastructure;

namespace Slotify.Payments.Tests;

public class PaymentsMetricsTests
{
    [Fact]
    public void Meter_is_named_Slotify_Payments_and_created_through_the_meter_factory()
    {
        var factory = new RecordingMeterFactory();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IMeterFactory>(factory);
        builder.AddPaymentsModule();
        using var host = builder.Build();

        var metrics = host.Services.GetRequiredService<PaymentsMetrics>();

        Assert.Equal("Slotify.Payments", PaymentsMetrics.MeterName);
        Assert.Equal("Slotify.Payments", metrics.Meter.Name);
        Assert.Equal(["Slotify.Payments"], factory.Created);
    }

    private sealed class RecordingMeterFactory : IMeterFactory
    {
        public List<string> Created { get; } = [];

        public Meter Create(MeterOptions options)
        {
            Created.Add(options.Name);
            return new Meter(options.Name, options.Version, options.Tags, this);
        }

        public void Dispose()
        {
        }
    }
}
