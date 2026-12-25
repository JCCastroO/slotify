using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;
using Slotify.Booking.Application;
using Slotify.Booking.Contracts;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class BookingDepositContractTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAt = CreatedAt + Reservation.PaymentWindow;

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task<Reservation> SeedAsync(string connectionString, int priceInCents = 5000)
    {
        await using var context = NewContext(connectionString);
        var reservation = Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DateTimeOffset(2030, 5, 6, 10, 0, 0, TimeSpan.Zero),
            new BookedService("Cut", 60, priceInCents, "BRL"),
            CreatedAt);
        context.Set<Reservation>().Add(reservation);
        await context.SaveChangesAsync();
        return reservation;
    }

    private IBookingDepositContract ContractFor(BookingDbContext context) =>
        new BookingDepositContract(new ReservationRepository(context), context, context, new BookingMetrics(meterFactory));

    private async Task<ConfirmPaidResult> ConfirmAsync(string connectionString, Guid id, DateTimeOffset paidAt)
    {
        await using var context = NewContext(connectionString);
        return await ContractFor(context).ConfirmPaidAsync(id, paidAt, default);
    }

    private async Task<DepositInfoResult> InfoAsync(string connectionString, Guid id, Guid clientId)
    {
        await using var context = NewContext(connectionString);
        return await ContractFor(context).GetDepositInfoAsync(id, clientId, default);
    }

    private MetricCollector<long> CollectCalls() =>
        new(meterFactory, BookingMetrics.MeterName, BookingMetrics.ContractCallsName);

    private static async Task<int> ExpireLikeTheJobAsync(string connectionString, Guid id, DateTimeOffset now)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE booking.bookings SET status = 'expired', version = version + 1 WHERE id = @id AND status = 'pending' AND expires_at <= @now",
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("now", now);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<(string Status, int Version)> RowAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT status, version FROM booking.bookings WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetInt32(1));
    }

    private static async Task SetStatusAsync(string connectionString, Guid id, string status)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE booking.bookings SET status = @status, cancelled_at = CASE WHEN @status = 'cancelled' THEN now() END, cancelled_by = CASE WHEN @status = 'cancelled' THEN gen_random_uuid() END WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Deposit_info_of_a_pending_booking_has_price_status_and_expiry()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);

        var result = await InfoAsync(connectionString, booking.Id, booking.ClientId);

        Assert.Equal(DepositInfoStatus.Found, result.Status);
        Assert.Equal(new DepositInfo(5000, DepositBookingStatus.Pending, ExpiresAt), result.Info);
    }

    [Theory]
    [InlineData("confirmed", DepositBookingStatus.Confirmed)]
    [InlineData("cancelled", DepositBookingStatus.Cancelled)]
    [InlineData("expired", DepositBookingStatus.Expired)]
    public async Task Deposit_info_has_no_expiry_unless_the_booking_is_pending(string stored, DepositBookingStatus expected)
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);
        await SetStatusAsync(connectionString, booking.Id, stored);

        var result = await InfoAsync(connectionString, booking.Id, booking.ClientId);

        Assert.Equal(new DepositInfo(5000, expected, null), result.Info);
    }

    [Fact]
    public async Task Deposit_info_is_not_found_for_a_missing_booking_and_for_another_clients_booking_without_leaking()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);

        var other = await InfoAsync(connectionString, booking.Id, Guid.NewGuid());
        var missing = await InfoAsync(connectionString, Guid.NewGuid(), booking.ClientId);

        Assert.Equal(DepositInfoResult.NotFound, other);
        Assert.Equal(DepositInfoResult.NotFound, missing);
        Assert.Null(other.Info);
    }

    [Fact]
    public async Task Confirm_inside_the_window_confirms_and_bumps_the_version_even_when_the_expiry_has_not_run()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);

        var result = await ConfirmAsync(connectionString, booking.Id, ExpiresAt);

        Assert.Equal(ConfirmPaidResult.Confirmed, result);
        Assert.Equal(("confirmed", 2), await RowAsync(connectionString, booking.Id));
    }

    [Fact]
    public async Task Confirm_again_is_idempotent_and_writes_nothing()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);
        await ConfirmAsync(connectionString, booking.Id, ExpiresAt);

        var again = await ConfirmAsync(connectionString, booking.Id, ExpiresAt.AddHours(1));

        Assert.Equal(ConfirmPaidResult.AlreadyConfirmed, again);
        Assert.Equal(("confirmed", 2), await RowAsync(connectionString, booking.Id));
    }

    [Fact]
    public async Task Confirm_after_the_expiry_instant_expires_the_booking_in_the_same_transaction()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);

        var result = await ConfirmAsync(connectionString, booking.Id, ExpiresAt.AddSeconds(1));

        Assert.Equal(ConfirmPaidResult.TooLate, result);
        Assert.Equal(("expired", 2), await RowAsync(connectionString, booking.Id));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task Confirm_of_a_cancelled_or_expired_booking_is_not_pending_and_writes_nothing(string stored)
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);
        await SetStatusAsync(connectionString, booking.Id, stored);

        var result = await ConfirmAsync(connectionString, booking.Id, ExpiresAt.AddHours(-1));

        Assert.Equal(ConfirmPaidResult.NotPending, result);
        Assert.Equal((stored, 1), await RowAsync(connectionString, booking.Id));
    }

    [Fact]
    public async Task Confirm_of_a_missing_booking_throws_and_is_counted_as_an_error()
    {
        var connectionString = await MigratedAsync();
        var calls = CollectCalls();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmAsync(connectionString, Guid.NewGuid(), ExpiresAt));

        AssertCalled(calls, "confirm_paid", "error");
    }

    [Fact]
    public async Task Calls_are_counted_by_operation_and_outcome_after_commit()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);
        var calls = CollectCalls();

        await InfoAsync(connectionString, booking.Id, booking.ClientId);
        await InfoAsync(connectionString, booking.Id, Guid.NewGuid());
        await ConfirmAsync(connectionString, booking.Id, ExpiresAt);
        await ConfirmAsync(connectionString, booking.Id, ExpiresAt);

        var seen = calls.GetMeasurementSnapshot().Select(m => $"{m.Tags["operation"]}/{m.Tags["outcome"]}={m.Value}").Order();
        Assert.Equal(
            ["confirm_paid/already_confirmed=1", "confirm_paid/confirmed=1", "get_deposit_info/found=1", "get_deposit_info/not_found=1"],
            seen);
        Assert.All(calls.GetMeasurementSnapshot(), m => Assert.Equal(2, m.Tags.Count));
    }

    private static void AssertCalled(MetricCollector<long> calls, string operation, string outcome)
    {
        var measurement = Assert.Single(calls.GetMeasurementSnapshot());
        Assert.Equal(operation, measurement.Tags["operation"]);
        Assert.Equal(outcome, measurement.Tags["outcome"]);
    }

    [Fact]
    public async Task When_the_job_expiry_runs_first_a_confirm_is_not_pending_and_the_booking_stays_expired()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);
        Assert.Equal(1, await ExpireLikeTheJobAsync(connectionString, booking.Id, ExpiresAt));

        var result = await ConfirmAsync(connectionString, booking.Id, ExpiresAt);

        Assert.Equal(ConfirmPaidResult.NotPending, result);
        Assert.Equal(("expired", 2), await RowAsync(connectionString, booking.Id));
    }

    [Fact]
    public async Task When_the_confirm_wins_the_lock_the_waiting_expiry_updates_nothing()
    {
        var connectionString = await MigratedAsync();
        var booking = await SeedAsync(connectionString);

        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand($"SELECT 1 FROM booking.bookings WHERE id = '{booking.Id}' FOR NO KEY UPDATE", holder, transaction))
        {
            await lockCommand.ExecuteNonQueryAsync();
        }

        var confirming = ConfirmAsync(connectionString, booking.Id, ExpiresAt);
        await Task.Delay(500);
        Assert.False(confirming.IsCompleted);
        var expiring = ExpireLikeTheJobAsync(connectionString, booking.Id, ExpiresAt.AddMinutes(1));
        await Task.Delay(200);
        await transaction.CommitAsync();

        var confirmed = await confirming;
        var expiredRows = await expiring;

        Assert.Equal(ConfirmPaidResult.Confirmed, confirmed);
        Assert.Equal(0, expiredRows);
        Assert.Equal(("confirmed", 2), await RowAsync(connectionString, booking.Id));
    }

    [Fact]
    public async Task A_confirm_racing_the_expiry_has_exactly_one_winner_and_the_result_says_which()
    {
        var connectionString = await MigratedAsync();
        var now = ExpiresAt.AddMinutes(1);

        for (var i = 0; i < 20; i++)
        {
            var booking = await SeedAsync(connectionString);
            var late = i % 2 == 1;
            var gate = new TaskCompletionSource();
            var confirming = Task.Run(async () =>
            {
                await gate.Task;
                return await ConfirmAsync(connectionString, booking.Id, late ? ExpiresAt.AddSeconds(1) : ExpiresAt);
            });
            var expiring = Task.Run(async () =>
            {
                await gate.Task;
                return await ExpireLikeTheJobAsync(connectionString, booking.Id, now);
            });
            gate.SetResult();

            var confirm = await confirming;
            var expiredRows = await expiring;
            var row = await RowAsync(connectionString, booking.Id);

            Assert.Equal(2, row.Version);
            if (expiredRows == 1)
            {
                Assert.Equal("expired", row.Status);
                Assert.Equal(ConfirmPaidResult.NotPending, confirm);
            }
            else
            {
                Assert.Equal(late ? "expired" : "confirmed", row.Status);
                Assert.Equal(late ? ConfirmPaidResult.TooLate : ConfirmPaidResult.Confirmed, confirm);
            }
        }
    }
}
