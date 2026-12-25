using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Slotify.ServiceDefaults.Cleanup;

namespace Slotify.Booking.Tests;

public class CleanupServiceTests
{
    private sealed class RecordingTask(string name, bool fails = false) : ICleanupTask
    {
        public string Name => name;

        public List<DateTimeOffset> Runs { get; } = [];

        public Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            Runs.Add(now);
            return fails ? throw new InvalidOperationException("boom") : Task.FromResult(1);
        }
    }

    private static CleanupService Create(FakeTimeProvider clock, bool enabled, params ICleanupTask[] tasks)
    {
        var services = new ServiceCollection();
        foreach (var task in tasks)
        {
            services.AddScoped(_ => task);
        }

        var provider = services.BuildServiceProvider();
        return new CleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            clock,
            Options.Create(new CleanupOptions { Enabled = enabled }),
            NullLogger<CleanupService>.Instance);
    }

    [Fact]
    public async Task RunOnce_runs_every_task_and_a_failing_one_does_not_stop_the_others()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var first = new RecordingTask("first");
        var failing = new RecordingTask("failing", fails: true);
        var last = new RecordingTask("last");
        var service = Create(clock, true, first, failing, last);

        await service.RunOnceAsync(default);

        Assert.Equal([clock.GetUtcNow()], first.Runs);
        Assert.Single(failing.Runs);
        Assert.Equal([clock.GetUtcNow()], last.Runs);
    }

    [Fact]
    public async Task Service_runs_at_startup_and_then_once_a_day()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var task = new RecordingTask("daily");
        var service = Create(clock, true, task);

        await service.StartAsync(default);
        await WaitForAsync(() => task.Runs.Count == 1);
        clock.Advance(TimeSpan.FromHours(23));
        await Task.Delay(100);
        Assert.Single(task.Runs);
        clock.Advance(TimeSpan.FromHours(1));
        await WaitForAsync(() => task.Runs.Count == 2);
        await service.StopAsync(default);

        Assert.Equal(new DateTimeOffset(2030, 1, 2, 0, 0, 0, TimeSpan.Zero), task.Runs[1]);
    }

    [Fact]
    public async Task Disabled_service_runs_nothing()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var task = new RecordingTask("never");
        var service = Create(clock, false, task);

        await service.StartAsync(default);
        clock.Advance(TimeSpan.FromDays(3));
        await Task.Delay(100);
        await service.StopAsync(default);

        Assert.Empty(task.Runs);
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
}
