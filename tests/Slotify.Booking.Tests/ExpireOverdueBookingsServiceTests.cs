using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure;

namespace Slotify.Booking.Tests;

public class ExpireOverdueBookingsServiceTests
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider clock = new(Start);
    private readonly FakeLogger<ExpireOverdueBookingsService> logger = new();

    private sealed class ScriptedExpiry(Func<int, CancellationToken, Task<int>>? script = null) : IOverdueBookingExpiry
    {
        public List<DateTimeOffset> Runs { get; } = [];

        public Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            Runs.Add(now);
            return script is null ? Task.FromResult(0) : script(Runs.Count, cancellationToken);
        }
    }

    private ExpireOverdueBookingsService Create(IServiceScopeFactory scopeFactory, bool enabled = true) =>
        new(scopeFactory, clock, Options.Create(new ExpireOverdueBookingsOptions { Enabled = enabled }), logger);

    private static IServiceScopeFactory Scopes(IOverdueBookingExpiry expiry) =>
        new ServiceCollection().AddScoped(_ => expiry).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private IReadOnlyList<FakeLogRecord> Records => logger.Collector.GetSnapshot();

    private static Guid RunId(FakeLogRecord record) => Guid.Parse(record.GetStructuredStateValue("RunId")!);

    [Fact]
    public async Task Runs_at_startup_and_then_every_30_seconds_on_the_time_provider()
    {
        var expiry = new ScriptedExpiry();
        var service = Create(Scopes(expiry));

        await service.StartAsync(default);
        await WaitForAsync(() => expiry.Runs.Count == 1);
        clock.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromMilliseconds(1));
        await Task.Delay(100);
        Assert.Single(expiry.Runs);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForAsync(() => expiry.Runs.Count == 2);
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitForAsync(() => expiry.Runs.Count == 3);
        await service.StopAsync(default);

        Assert.Equal([Start, Start.AddSeconds(30), Start.AddSeconds(60)], expiry.Runs);
        Assert.Empty(Records);
    }

    [Fact]
    public async Task A_failed_run_is_logged_with_its_run_id_and_the_next_tick_still_works()
    {
        var expiry = new ScriptedExpiry((run, _) => run == 1 ? throw new InvalidOperationException("boom") : Task.FromResult(2));
        var service = Create(Scopes(expiry));

        await service.StartAsync(default);
        await WaitForAsync(() => Records.Count == 1);
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitForAsync(() => Records.Count == 2);
        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(default);

        var failure = Records[0];
        Assert.Equal(LogLevel.Error, failure.Level);
        Assert.IsType<InvalidOperationException>(failure.Exception);
        var success = Records[1];
        Assert.Equal(LogLevel.Information, success.Level);
        Assert.Equal("2", success.GetStructuredStateValue("Expired"));
        Assert.NotEqual(Guid.Empty, RunId(failure));
        Assert.NotEqual(RunId(failure), RunId(success));
    }

    [Fact]
    public async Task A_failure_to_create_the_scope_does_not_stop_the_loop()
    {
        var scopes = new ThrowingScopeFactory();
        var service = Create(scopes);

        await service.StartAsync(default);
        await WaitForAsync(() => Records.Count == 1);
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitForAsync(() => Records.Count == 2);
        Assert.False(service.ExecuteTask!.IsCompleted);
        await service.StopAsync(default);

        Assert.All(Records, record => Assert.Equal(LogLevel.Error, record.Level));
    }

    [Fact]
    public async Task A_cancellation_that_is_not_the_shutdown_is_logged_as_a_failure()
    {
        var expiry = new ScriptedExpiry((_, _) => throw new OperationCanceledException());
        var service = Create(Scopes(expiry));

        await service.RunOnceAsync(default);

        Assert.Equal(LogLevel.Error, Assert.Single(Records).Level);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopping_during_a_run_ends_quietly(bool surfacesAsAnotherException)
    {
        var expiry = new ScriptedExpiry(async (_, token) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (surfacesAsAnotherException)
            {
                throw new InvalidOperationException("connection closed while cancelling");
            }

            return 0;
        });
        var service = Create(Scopes(expiry));
        await service.StartAsync(default);
        await WaitForAsync(() => expiry.Runs.Count == 1);

        await service.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));

        if (!surfacesAsAnotherException)
        {
            Assert.Empty(Records);
            return;
        }

        var record = Assert.Single(Records);
        Assert.Equal(LogLevel.Debug, record.Level);
        Assert.IsType<InvalidOperationException>(record.Exception);
        Assert.NotEqual(Guid.Empty, RunId(record));
    }

    [Fact]
    public async Task Disabled_job_runs_nothing()
    {
        var expiry = new ScriptedExpiry();
        var service = Create(Scopes(expiry), enabled: false);

        await service.StartAsync(default);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty(expiry.Runs);
    }

    [Fact]
    public void The_booking_module_registers_the_job_enabled_every_30_seconds()
    {
        using var host = Build();

        Assert.Single(host.Services.GetServices<IHostedService>().OfType<ExpireOverdueBookingsService>());
        var options = host.Services.GetRequiredService<IOptions<ExpireOverdueBookingsOptions>>().Value;
        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.Interval);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:30")]
    [InlineData("00:00:00.5")]
    [InlineData("2.00:00:00")]
    public async Task An_invalid_interval_fails_the_host_start(string interval)
    {
        using var host = Build(("Booking:ExpiryJob:Interval", interval));

        var failure = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("Booking:ExpiryJob:Interval", failure.Message);
    }

    private static IHost Build(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateApplicationBuilder();
        foreach (var (key, value) in settings)
        {
            builder.Configuration[key] = value;
        }

        builder.AddBookingModule();
        return builder.Build();
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("no scope");
    }
}
