using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using static Slotify.Booking.Tests.OutboxDispatcherHarness;

namespace Slotify.Booking.Tests;

public class OutboxDispatcherHostingTests
{
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=unused;Username=postgres;Password=unused;Timeout=2";

    private readonly FakeTimeProvider clock = new(Now);

    private readonly ConsumerProbe probe = new();

    [Fact]
    public void The_booking_module_registers_the_dispatcher_with_the_default_settings()
    {
        var builder = Host.CreateApplicationBuilder();
        Slotify.Booking.Infrastructure.BookingModule.AddBookingModule(builder);
        using var host = builder.Build();

        Assert.NotNull(Dispatcher(host));
        var options = host.Services.GetRequiredService<IOptionsMonitor<OutboxOptions>>().Get("Booking");
        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(1), options.PollInterval);
        Assert.Equal(20, options.BatchSize);
        Assert.Equal(TimeSpan.FromSeconds(60), options.LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(10), options.DeliveryTimeout);
    }

    [Theory]
    [InlineData("PollInterval", "00:00:00")]
    [InlineData("PollInterval", "02:00:00")]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchSize", "1001")]
    [InlineData("DeliveryTimeout", "00:00:00")]
    [InlineData("DeliveryTimeout", "00:00:55")]
    [InlineData("LeaseDuration", "00:00:15")]
    [InlineData("LeaseDuration", "2.00:00:00")]
    public async Task Invalid_settings_fail_the_host_start(string setting, string value)
    {
        using var host = Build(Unreachable, clock, probe, settings: ($"Booking:Outbox:{setting}", value));

        var failure = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("Booking:Outbox", failure.Message);
    }

    [Fact]
    public async Task A_disabled_dispatcher_logs_one_line_and_stops()
    {
        using var host = Build(Unreachable, clock, probe);
        var dispatcher = Dispatcher(host);

        await host.StartAsync();
        await dispatcher.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromMinutes(5));
        await host.StopAsync();

        var record = Assert.Single(DispatcherLogs(host));
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Contains("disabled", record.Message);
    }

    [Fact]
    public async Task A_database_error_is_logged_without_the_exception_and_the_next_poll_still_runs()
    {
        using var host = Build(Unreachable, clock, probe, settings: ("Booking:Outbox:Enabled", "true"));
        var dispatcher = Dispatcher(host);

        await host.StartAsync();
        await WaitForAsync(() => DispatcherLogs(host).Count == 1);
        // The retrying strategy gives up after a few real seconds; then the loop waits on the fake clock.
        await WaitForAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return DispatcherLogs(host).Count >= 2;
        });
        Assert.False(dispatcher.ExecuteTask!.IsCompleted);
        await host.StopAsync();

        Assert.All(DispatcherLogs(host), record =>
        {
            Assert.Equal(LogLevel.Error, record.Level);
            Assert.Null(record.Exception);
            Assert.NotEmpty(record.GetStructuredStateValue("ExceptionType")!);
        });
    }

    [Fact]
    public void A_consumer_name_is_registered_only_once()
    {
        var services = new ServiceCollection();
        services.AddIntegrationEventConsumer<OutboxTestEvent, FirstTestHandler>("booking.same");

        Assert.Throws<InvalidOperationException>(
            () => services.AddIntegrationEventConsumer<OutboxTestEvent, SecondTestHandler>("booking.same"));
    }

    [Fact]
    public async Task A_consumer_of_an_unregistered_event_fails_the_host_start()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Booking:ExpiryJob:Enabled"] = "false";
        builder.Configuration["Cleanup:Enabled"] = "false";
        Slotify.Booking.Infrastructure.BookingModule.AddBookingModule(builder);
        builder.Services.AddIntegrationEventConsumer<OutboxTestEvent, FirstTestHandler>("booking.unregistered");
        using var host = builder.Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
    }
}
