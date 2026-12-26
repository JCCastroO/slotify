using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class ChargePersistenceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.FromHours(2));
    private static readonly DateTimeOffset ExpiresAt = CreatedAt.AddMinutes(15);

    private static PaymentsDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PaymentsDbContext>();
        builder.UsePaymentsNpgsql(connectionString);
        return new PaymentsDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static string NewTxid() => Guid.NewGuid().ToString("N");

    private static Charge NewCharge(Guid? bookingId = null, string? txid = null, int amount = 1500)
    {
        Assert.True(Charge.Create(bookingId ?? Guid.NewGuid(), txid ?? NewTxid(), "00020126pix", amount, ExpiresAt, CreatedAt).TryGetValue(out var charge));
        return charge;
    }

    private static async Task<Result_> SaveAsync(string connectionString, Charge charge)
    {
        await using var context = NewContext(connectionString);
        new ChargeRepository(context).Add(charge);
        var result = await ((IPaymentsUnitOfWork)context).SaveChangesAsync(CancellationToken.None);
        return new Result_(result.IsSuccess, result.Exception);
    }

    private sealed record Result_(bool IsSuccess, Exception? Error);

    [Fact]
    public async Task Charge_maps_to_payments_charges_with_the_spec_columns()
    {
        var connectionString = await MigratedAsync();

        var columns = await Strings(
            connectionString,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'payments' AND table_name = 'charges' ORDER BY ordinal_position");

        Assert.Equal(
            ["id", "booking_id", "txid", "pix_code", "amount_in_cents", "status", "expires_at", "paid_at", "created_at", "version"],
            columns);
    }

    [Fact]
    public async Task A_saved_charge_is_read_back_by_booking_and_by_txid()
    {
        var connectionString = await MigratedAsync();
        var charge = NewCharge();
        Assert.True((await SaveAsync(connectionString, charge)).IsSuccess);

        await using var context = NewContext(connectionString);
        var repository = new ChargeRepository(context);
        var byBooking = await repository.GetByBookingIdAsync(charge.BookingId, CancellationToken.None);
        var byTxid = await repository.GetByTxidAsync(charge.Txid, CancellationToken.None);

        Assert.NotNull(byBooking);
        Assert.Equal(charge.Id, byBooking.Id);
        Assert.Equal(charge.PixCode, byBooking.PixCode);
        Assert.Equal(1500, byBooking.AmountInCents);
        Assert.Equal(ChargeStatus.Pending, byBooking.Status);
        Assert.Equal(ExpiresAt.ToUniversalTime(), byBooking.ExpiresAt);
        Assert.Null(byBooking.PaidAt);
        Assert.Equal(charge.Id, byTxid?.Id);
        Assert.Null(await repository.GetByBookingIdAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Null(await repository.GetByTxidAsync(NewTxid(), CancellationToken.None));
    }

    [Fact]
    public async Task A_second_charge_for_the_same_booking_is_mapped_to_the_already_exists_error()
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        Assert.True((await SaveAsync(connectionString, NewCharge(bookingId))).IsSuccess);

        var second = await SaveAsync(connectionString, NewCharge(bookingId));

        Assert.False(second.IsSuccess);
        Assert.Same(PaymentsErrors.ChargeAlreadyExists, second.Error);
    }

    [Fact]
    public async Task A_second_charge_with_the_same_txid_is_not_mapped_and_propagates()
    {
        var connectionString = await MigratedAsync();
        var txid = NewTxid();
        Assert.True((await SaveAsync(connectionString, NewCharge(txid: txid))).IsSuccess);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(connectionString, NewCharge(txid: txid)));

        var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal("ux_charges_txid", postgresException.ConstraintName);
    }

    [Fact]
    public async Task The_unique_indexes_and_check_constraints_exist()
    {
        var connectionString = await MigratedAsync();

        var indexes = await Strings(
            connectionString,
            "SELECT indexname FROM pg_indexes WHERE schemaname = 'payments' AND tablename IN ('charges', 'webhook_events') AND indexdef LIKE 'CREATE UNIQUE%' ORDER BY indexname");
        var checks = await Strings(
            connectionString,
            "SELECT conname FROM pg_constraint WHERE contype = 'c' AND connamespace = 'payments'::regnamespace ORDER BY conname");

        Assert.Equal(["pk_charges", "pk_webhook_events", "ux_charges_booking_id", "ux_charges_txid"], indexes);
        Assert.Equal(
            ["ck_charges_amount", "ck_charges_paid", "ck_charges_status", "ck_charges_version", "ck_outbox_messages_status", "ck_webhook_events_event_id"],
            checks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3_000_001)]
    public async Task The_amount_check_rejects_zero_and_more_than_30_percent_of_the_maximum_price(int amount)
    {
        var connectionString = await MigratedAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(() => Execute(
            connectionString,
            $"INSERT INTO payments.charges (id, booking_id, txid, pix_code, amount_in_cents, status, expires_at, created_at, version) VALUES (gen_random_uuid(), gen_random_uuid(), '{NewTxid()}', 'p', {amount}, 'pending', now(), now(), 1)"));

        Assert.Equal("ck_charges_amount", exception.ConstraintName);
    }

    [Fact]
    public async Task The_maximum_amount_is_accepted()
    {
        var connectionString = await MigratedAsync();

        Assert.True((await SaveAsync(connectionString, NewCharge(amount: 3_000_000))).IsSuccess);
    }

    [Fact]
    public async Task The_status_check_rejects_an_unknown_status()
    {
        var connectionString = await MigratedAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(() => Execute(
            connectionString,
            $"INSERT INTO payments.charges (id, booking_id, txid, pix_code, amount_in_cents, status, expires_at, created_at, version) VALUES (gen_random_uuid(), gen_random_uuid(), '{NewTxid()}', 'p', 100, 'unknown', now(), now(), 1)"));

        Assert.Equal("ck_charges_status", exception.ConstraintName);
    }

    [Fact]
    public async Task A_paid_charge_round_trips_with_its_status_and_paid_at()
    {
        var connectionString = await MigratedAsync();
        var charge = NewCharge();
        charge.ApplyPayment(CreatedAt.AddMinutes(3), BookingOutcome.Confirmed);
        Assert.True((await SaveAsync(connectionString, charge)).IsSuccess);

        await using var context = NewContext(connectionString);
        var stored = await new ChargeRepository(context).GetByTxidAsync(charge.Txid, CancellationToken.None);

        Assert.Equal(ChargeStatus.Paid, stored!.Status);
        Assert.Equal(CreatedAt.AddMinutes(3).ToUniversalTime(), stored.PaidAt);
        Assert.Equal(2, stored.Version);
    }

    [Fact]
    public async Task Webhook_events_are_recorded_once_and_marked_processed_once()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        IWebhookEvents events = new WebhookEvents(context);
        var txid = NewTxid();

        Assert.True(await events.TryRecordAsync("evt_1", txid, CreatedAt, CancellationToken.None));
        Assert.False(await events.TryRecordAsync("evt_1", txid, CreatedAt, CancellationToken.None));
        Assert.False(await events.IsProcessedAsync("evt_1", CancellationToken.None));
        Assert.True(await events.MarkProcessedAsync("evt_1", CreatedAt.AddSeconds(1), CancellationToken.None));
        Assert.False(await events.MarkProcessedAsync("evt_1", CreatedAt.AddSeconds(2), CancellationToken.None));
        Assert.True(await events.IsProcessedAsync("evt_1", CancellationToken.None));
        Assert.False(await events.IsProcessedAsync("evt_unknown", CancellationToken.None));
    }

    [Fact]
    public async Task The_webhook_event_id_check_rejects_non_visible_ascii()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        IWebhookEvents events = new WebhookEvents(context);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => events.TryRecordAsync("has space", NewTxid(), CreatedAt, CancellationToken.None));

        Assert.Equal("ck_webhook_events_event_id", exception.ConstraintName);
    }

    [Fact]
    public async Task Transactions_commit_the_work_and_roll_back_a_failed_result()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var transactions = (IPaymentsTransactions)context;
        var repository = new ChargeRepository(context);
        var kept = NewCharge();
        var dropped = NewCharge();

        var committed = await transactions.ExecuteAsync<bool>(async token =>
        {
            repository.Add(kept);
            await context.SaveChangesAsync(token);
            return OperationResult.Result.Success(true);
        }, null, CancellationToken.None);
        var rolledBack = await transactions.ExecuteAsync<bool>(async token =>
        {
            repository.Add(dropped);
            await context.SaveChangesAsync(token);
            return OperationResult.Result.Error<bool>(PaymentsErrors.ChargeAlreadyExists);
        }, null, CancellationToken.None);

        Assert.True(committed.IsSuccess);
        Assert.False(rolledBack.IsSuccess);
        Assert.NotNull(await repository.GetByTxidAsync(kept.Txid, CancellationToken.None));
        Assert.Null(await repository.GetByTxidAsync(dropped.Txid, CancellationToken.None));
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> Strings(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
