using System.Data.Common;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class BookingDeadlockRetryTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Ten = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);

    private static BookingDbContext NewContext(string connectionString, IBookingDeadlockRetryRecorder? recorder, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString, recorder);
        builder.AddInterceptors(interceptors);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString, null);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static Task<Result<Guid>> RunBookingAsync(BookingDbContext context, Guid professional, Action onAttempt) =>
        ((IBookingTransactions)context).ExecuteAsync<Guid>(
            async ct =>
            {
                onAttempt();
                var reservation = Reservation.Create(
                    Guid.NewGuid(), professional, Guid.NewGuid(), Guid.NewGuid(), Ten,
                    new BookedService("Cut", 45, 5000, "BRL"), CreatedAt);
                new ReservationRepository(context).Add(reservation);
                var saved = await ((IBookingUnitOfWork)context).SaveChangesAsync(ct);
                return saved.IsSuccess ? Result.Success(reservation.Id) : Result.Error<Guid>(saved.Exception!);
            },
            null,
            default);

    private static async Task<long> CountAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM booking.bookings", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task A_deadlock_40P01_reruns_the_whole_work_and_counts_each_retry(int deadlocks)
    {
        var connectionString = await MigratedAsync();
        var recorder = new CountingRecorder();
        var interceptor = new FailingInsertInterceptor(deadlocks, PostgresErrorCodes.DeadlockDetected);
        await using var context = NewContext(connectionString, recorder, interceptor);
        var attempts = 0;

        var result = await RunBookingAsync(context, Guid.NewGuid(), () => attempts++);

        Assert.True(result.IsSuccess);
        Assert.Equal(deadlocks + 1, attempts);
        Assert.Equal(deadlocks, recorder.Retries);
        Assert.Equal(deadlocks + 1, interceptor.Inserts);
        Assert.Equal(1L, await CountAsync(connectionString));
    }

    [Fact]
    public async Task Retries_stop_at_the_configured_maximum_and_the_deadlock_surfaces()
    {
        var connectionString = await MigratedAsync();
        var recorder = new CountingRecorder();
        var interceptor = new FailingInsertInterceptor(int.MaxValue, PostgresErrorCodes.DeadlockDetected);
        await using var context = NewContext(connectionString, recorder, interceptor);
        var attempts = 0;

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            RunBookingAsync(context, Guid.NewGuid(), () => attempts++));

        Assert.Equal(BookingDbContextOptions.MaxRetryCount + 1, attempts);
        Assert.Equal(BookingDbContextOptions.MaxRetryCount, recorder.Retries);
        Assert.Contains("40P01", failure.ToString());
        Assert.Equal(0L, await CountAsync(connectionString));
    }

    [Fact]
    public async Task An_exclusion_violation_23P01_runs_the_work_once_and_is_not_counted()
    {
        var connectionString = await MigratedAsync();
        var recorder = new CountingRecorder();
        var interceptor = new FailingInsertInterceptor(int.MaxValue, PostgresErrorCodes.ExclusionViolation);
        await using var context = NewContext(connectionString, recorder, interceptor);
        var attempts = 0;

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            RunBookingAsync(context, Guid.NewGuid(), () => attempts++));

        Assert.Equal(1, attempts);
        Assert.Equal(1, interceptor.Inserts);
        Assert.Equal(0, recorder.Retries);
        Assert.Contains("23P01", failure.ToString());
    }

    [Fact]
    public async Task A_retry_of_another_transient_error_is_not_counted_as_a_deadlock()
    {
        var connectionString = await MigratedAsync();
        var recorder = new CountingRecorder();
        var interceptor = new FailingInsertInterceptor(1, PostgresErrorCodes.SerializationFailure);
        await using var context = NewContext(connectionString, recorder, interceptor);
        var attempts = 0;

        var result = await RunBookingAsync(context, Guid.NewGuid(), () => attempts++);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, attempts);
        Assert.Equal(0, recorder.Retries);
    }

    [Fact]
    public void The_booking_metrics_expose_the_deadlock_retries_counter_on_the_booking_meter()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddBookingModule();
        using var host = builder.Build();
        var measurements = new List<(string Instrument, long Value)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == BookingMetrics.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => measurements.Add((instrument.Name, value)));
        listener.Start();

        host.Services.GetRequiredService<IBookingDeadlockRetryRecorder>().DeadlockRetried();

        Assert.Equal("slotify.booking.deadlock_retries", BookingMetrics.DeadlockRetriesName);
        Assert.Equal([("slotify.booking.deadlock_retries", 1L)], measurements);
    }

    private sealed class CountingRecorder : IBookingDeadlockRetryRecorder
    {
        public int Retries { get; private set; }

        public void DeadlockRetried() => Retries++;
    }

    private sealed class FailingInsertInterceptor(int failures, string sqlState) : DbCommandInterceptor
    {
        public int Inserts { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO", StringComparison.Ordinal))
            {
                Inserts++;
                if (Inserts <= failures)
                {
                    throw new PostgresException("simulated", "ERROR", "ERROR", sqlState);
                }
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
