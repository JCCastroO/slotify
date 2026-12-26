using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slotify.Booking.Application;

namespace Slotify.Booking.Infrastructure;

internal sealed partial class ExpireOverdueBookingsService(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<ExpireOverdueBookingsOptions> options,
    ILogger<ExpireOverdueBookingsService> logger) : BackgroundService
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
        var runId = Guid.NewGuid();
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var expiry = scope.ServiceProvider.GetRequiredService<IOverdueBookingExpiry>();
            var expired = await expiry.RunAsync(time.GetUtcNow(), cancellationToken);
            if (expired > 0)
            {
                LogExpired(runId, expired);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested)
        {
            LogFailedWhileStopping(exception, runId);
        }
        catch (Exception exception)
        {
            LogFailed(exception, runId);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking expiry job is disabled")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking expiry run {RunId} expired {Expired} bookings")]
    private partial void LogExpired(Guid runId, int expired);

    [LoggerMessage(Level = LogLevel.Error, Message = "Booking expiry run {RunId} failed")]
    private partial void LogFailed(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Booking expiry run {RunId} failed while stopping")]
    private partial void LogFailedWhileStopping(Exception exception, Guid runId);
}
