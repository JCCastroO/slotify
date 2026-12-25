using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class IdempotencyKeysTests(PostgresFixture postgres)
{
    private static readonly byte[] Hash = IdempotencyRequestHash.Compute(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UnixEpoch);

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

    [Fact]
    public async Task TryInsert_returns_true_once_and_false_for_the_same_client_and_key()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);

        Assert.True(await keys.TryInsertAsync(client, "abc", Hash, default));
        Assert.False(await keys.TryInsertAsync(client, "abc", Hash, default));
        Assert.True(await keys.TryInsertAsync(Guid.NewGuid(), "abc", Hash, default));
    }

    [Fact]
    public async Task Get_returns_null_for_unknown_key_then_hash_without_response()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);

        Assert.Null(await keys.GetAsync(client, "abc", default));

        await keys.TryInsertAsync(client, "abc", Hash, default);
        var entry = await keys.GetAsync(client, "abc", default);

        Assert.NotNull(entry);
        Assert.Equal(Hash, entry.RequestHash);
        Assert.Null(entry.Response);
    }

    [Fact]
    public async Task SaveResponse_round_trips_the_response()
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        var response = new CreatedBooking(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), client,
            new DateTimeOffset(2030, 5, 6, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 5, 6, 10, 30, 0, TimeSpan.Zero),
            "Haircut", 30, 5000, "BRL", "pending", new DateTimeOffset(2030, 5, 1, 9, 15, 0, TimeSpan.Zero));
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);
        await keys.TryInsertAsync(client, "abc", Hash, default);

        await keys.SaveResponseAsync(client, "abc", response, default);

        var entry = await keys.GetAsync(client, "abc", default);
        Assert.Equal(response, entry!.Response);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\there")]
    [InlineData("caf\u00e9")]
    [InlineData("new\nline")]
    public async Task Keys_outside_visible_ascii_are_rejected(string key)
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => keys.TryInsertAsync(Guid.NewGuid(), key, Hash, default));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
    }

    [Fact]
    public async Task Key_length_is_limited_to_100()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);

        Assert.True(await keys.TryInsertAsync(Guid.NewGuid(), new string('a', 100), Hash, default));
        Assert.True(await keys.TryInsertAsync(Guid.NewGuid(), "!~", Hash, default));
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => keys.TryInsertAsync(Guid.NewGuid(), new string('a', 101), Hash, default));

        Assert.Equal(IdempotencyKeyConfiguration.KeyLengthCheck, exception.ConstraintName);
    }

    [Fact]
    public async Task Request_hash_must_be_32_bytes()
    {
        var connectionString = await MigratedAsync();
        await using var context = NewContext(connectionString);
        var keys = new IdempotencyKeys(context);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => keys.TryInsertAsync(Guid.NewGuid(), "abc", new byte[31], default));

        Assert.Equal(IdempotencyKeyConfiguration.RequestHashCheck, exception.ConstraintName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_TryInsert_waits_for_the_first_transaction(bool commit)
    {
        var connectionString = await MigratedAsync();
        var client = Guid.NewGuid();
        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        await using var transaction = await first.Database.BeginTransactionAsync();
        Assert.True(await new IdempotencyKeys(first).TryInsertAsync(client, "abc", Hash, default));

        var pending = new IdempotencyKeys(second).TryInsertAsync(client, "abc", Hash, default);
        await Task.Delay(1000);
        Assert.False(pending.IsCompleted);

        if (commit)
        {
            await transaction.CommitAsync();
        }
        else
        {
            await transaction.RollbackAsync();
        }

        Assert.Equal(!commit, await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.NotNull(await new IdempotencyKeys(second).GetAsync(client, "abc", default));
    }
}
