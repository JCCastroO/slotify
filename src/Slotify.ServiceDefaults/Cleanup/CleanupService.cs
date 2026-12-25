using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Slotify.ServiceDefaults.Cleanup;

public sealed partial class CleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<CleanupOptions> options,
    ILogger<CleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled();
            return;
        }

        await Task.Yield();
        using var timer = new PeriodicTimer(settings.Interval, time);
        do
        {
            await RunOnceAsync(stoppingToken);
        }
        while (await WaitForNextAsync(timer, stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var now = time.GetUtcNow();
        foreach (var task in scope.ServiceProvider.GetServices<ICleanupTask>())
        {
            try
            {
                var deleted = await task.RunAsync(now, cancellationToken);
                LogCompleted(task.Name, deleted);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogFailed(exception, task.Name);
            }
        }
    }

    private static async Task<bool> WaitForNextAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleanup job is disabled")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleanup {Task} removed {Deleted} rows")]
    private partial void LogCompleted(string task, int deleted);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cleanup {Task} failed")]
    private partial void LogFailed(Exception exception, string task);
}
