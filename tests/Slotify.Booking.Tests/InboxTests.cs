using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using static Slotify.Booking.Tests.OutboxDispatcherHarness;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class InboxTests(PostgresFixture postgres)
{
    private const string First = FirstInboxTestHandler.Name;

    private const string Second = SecondInboxTestHandler.Name;

    private readonly FakeTimeProvider clock = new(Now);

    private readonly InboxProbe probe = new();

    [Fact]
    public async Task Delivering_the_same_message_twice_runs_the_work_once()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        using var host = BuildHost(connectionString);
        var duplicates = CollectDuplicates(host);

        await Dispatcher(host).RunOnceAsync(default);
        Assert.Empty(duplicates.GetMeasurementSnapshot());

        await RedeliverAsync(connectionString, id);
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([First, First], probe.Attempts);
        Assert.Equal([First], probe.Runs);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
        Assert.Equal(Now.UtcDateTime, await ScalarAsync(connectionString,
            $"SELECT processed_at FROM booking.inbox_messages WHERE message_id = '{id}' AND consumer = '{First}'"));
        var measurement = Assert.Single(duplicates.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(First, Assert.Single(measurement.Tags).Value);
        Assert.Equal("consumer", Assert.Single(measurement.Tags).Key);
        Assert.Equal("{message}", duplicates.Instrument!.Unit);
    }

    [Fact]
    public async Task Work_that_throws_leaves_no_inbox_row_and_a_retry_runs_it_again()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        probe.OnWork = _ => throw new NotSupportedException();
        using var host = BuildHost(connectionString);
        var duplicates = CollectDuplicates(host);

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal((0L, 0L), await CountAsync(connectionString));
        var failed = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 1, "System.NotSupportedException"), (failed.Status, failed.Attempts, failed.LastError));

        probe.OnWork = _ => Task.FromResult<Result<bool>>(Result.Success(true));
        clock.Advance(TimeSpan.FromMinutes(1));
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([First, First], probe.Runs);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
        Assert.Empty(duplicates.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task A_failed_transaction_result_makes_the_handler_throw_and_the_message_stays_pending()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        probe.OnWork = _ => Task.FromResult(Result.Error<bool>(new NotSupportedException()));
        using var host = BuildHost(connectionString);

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([First], probe.Runs);
        var row = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 1, "System.InvalidOperationException"), (row.Status, row.Attempts, row.LastError));
        Assert.Null(row.ProcessedAt);
        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task When_one_of_two_consumers_fails_only_that_one_runs_again()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        var fail = true;
        probe.OnWork = consumer => fail && consumer == First
            ? throw new NotSupportedException()
            : Task.FromResult<Result<bool>>(Result.Success(true));
        using var host = BuildHost(connectionString, twoConsumers: true);
        var duplicates = CollectDuplicates(host);

        await Dispatcher(host).RunOnceAsync(default);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Empty(duplicates.GetMeasurementSnapshot());

        fail = false;
        clock.Advance(TimeSpan.FromMinutes(1));
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([First, Second, First], probe.Runs);
        Assert.Equal((2L, 2L), await CountAsync(connectionString));
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
        var measurement = Assert.Single(duplicates.GetMeasurementSnapshot());
        Assert.Equal(Second, Assert.Single(measurement.Tags).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_deliveries_of_one_message_commit_the_work_once(bool firstFails)
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        var working = NewSignal();
        var finish = NewSignal();
        probe.OnWork = async _ =>
        {
            if (probe.Runs.Count == 1)
            {
                working.SetResult();
                await finish.Task;
                if (firstFails)
                {
                    throw new NotSupportedException();
                }
            }

            return Result.Success(true);
        };
        using var firstHost = BuildHost(connectionString);
        using var secondHost = BuildHost(connectionString);
        var firstDuplicates = CollectDuplicates(firstHost);
        var secondDuplicates = CollectDuplicates(secondHost);

        var first = Dispatcher(firstHost).RunOnceAsync(default);
        await working.Task.WaitAsync(TimeSpan.FromSeconds(20));
        // Expires the lease; the millisecond gives the second claim its own token.
        await ExecuteAsync(connectionString, "UPDATE booking.outbox_messages SET next_attempt_at = occurred_at");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var second = Dispatcher(secondHost).RunOnceAsync(default);
        await WaitForBlockedInsertAsync(connectionString);
        finish.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Equal(firstFails ? 2 : 1, probe.Runs.Count);
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
        Assert.Empty(firstDuplicates.GetMeasurementSnapshot());
        Assert.Equal(firstFails ? 0 : 1, Total(secondDuplicates));
    }

    [Fact]
    public async Task A_duplicate_whose_commit_is_retried_is_counted_once()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        // Commits per delivery: claim, consumer, mark. The fifth is the consumer of the redelivery.
        var hook = new CommitHook(committing: commit => commit == 5 ? throw TransientError() : Task.CompletedTask);
        using var host = BuildHost(connectionString, hook: hook);
        var duplicates = CollectDuplicates(host);

        await Dispatcher(host).RunOnceAsync(default);
        await RedeliverAsync(connectionString, id);
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(3, probe.Attempts.Count);
        Assert.Equal([First], probe.Runs);
        Assert.Equal(1, Total(duplicates));
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
    }

    [Fact]
    public async Task A_rerun_after_an_unknown_commit_skips_the_work_and_counts_no_duplicate()
    {
        var connectionString = await PreparedAsync();
        var id = await SeedMessageAsync(connectionString);
        var hook = new CommitHook(committed: commit => commit == 2 ? throw TransientError() : Task.CompletedTask);
        using var host = BuildHost(connectionString, hook: hook);
        var duplicates = CollectDuplicates(host);

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal([First], probe.Runs);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Empty(duplicates.GetMeasurementSnapshot());
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
    }

    [Fact]
    public async Task The_inbox_refuses_a_row_outside_a_transaction()
    {
        var connectionString = await PreparedAsync();
        using var host = BuildHost(connectionString);
        await using var scope = host.Services.CreateAsyncScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBookingInbox>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.TryAddAsync(Guid.CreateVersion7(), First, default));

        Assert.Equal((0L, 0L), await CountAsync(connectionString));
    }

    [Fact]
    public async Task The_migration_creates_the_table_and_its_primary_key()
    {
        var connectionString = await MigratedAsync(postgres);

        Assert.Equal(1L, await ScalarAsync(connectionString,
            "SELECT count(*) FROM booking.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddInboxMessages'"));
        Assert.Equal(
            "message_id uuid NO, consumer character varying(100) NO, processed_at timestamp with time zone NO",
            await ScalarAsync(connectionString,
                """
                SELECT string_agg(
                    concat_ws(' ', column_name, data_type || coalesce('(' || character_maximum_length || ')', ''), is_nullable),
                    ', ' ORDER BY ordinal_position)
                FROM information_schema.columns
                WHERE table_schema = 'booking' AND table_name = 'inbox_messages'
                """));
        Assert.Equal("pk_inbox_messages PRIMARY KEY (message_id, consumer)", await ScalarAsync(connectionString,
            """
            SELECT string_agg(conname || ' ' || pg_get_constraintdef(oid), ', ')
            FROM pg_constraint WHERE conrelid = 'booking.inbox_messages'::regclass AND contype <> 'n'
            """));
        await using var context = NewContext(connectionString);
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static PostgresException TransientError() =>
        new("connection lost", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);

    private async Task<string> PreparedAsync()
    {
        var connectionString = await MigratedAsync(postgres);
        // No key, so work that ran twice would show as two rows.
        await ExecuteAsync(connectionString, "CREATE TABLE booking.inbox_test_work (message_id uuid, consumer text)");
        return connectionString;
    }

    private IHost BuildHost(string connectionString, bool twoConsumers = false, CommitHook? hook = null) =>
        Build(connectionString, clock, new ConsumerProbe(), services =>
        {
            services.AddSingleton(probe);
            services.AddIntegrationEventConsumer<OtherOutboxTestEvent, FirstInboxTestHandler>(First);
            if (twoConsumers)
            {
                services.AddIntegrationEventConsumer<OtherOutboxTestEvent, SecondInboxTestHandler>(Second);
            }

            if (hook is not null)
            {
                services.ConfigureDbContext<BookingDbContext>(options => options.AddInterceptors(hook));
            }
        });

    private static async Task<Guid> SeedMessageAsync(string connectionString)
    {
        await using var context = NewContext(connectionString);
        var registry = new IntegrationEventRegistry();
        registry.Register<OtherOutboxTestEvent>(OtherOutboxTestEvent.TypeName);
        var message = new OtherOutboxTestEvent(Guid.CreateVersion7(), Now.AddMinutes(-10));
        new OutboxWriter(registry).Enqueue(context, message);
        await context.SaveChangesAsync();
        return message.MessageId;
    }

    private static MetricCollector<long> CollectDuplicates(IHost host) => Collect(host, "slotify.booking.inbox_duplicates_skipped");

    // As after a crash between the consumer's commit and the mark.
    private static Task RedeliverAsync(string connectionString, Guid id) =>
        ExecuteAsync(
            connectionString,
            $"""
            UPDATE booking.outbox_messages SET status = 'pending', processed_at = NULL, next_attempt_at = occurred_at
            WHERE id = '{id}'
            """);

    private static async Task<(long Inbox, long Work)> CountAsync(string connectionString) =>
        ((long)(await ScalarAsync(connectionString, "SELECT count(*) FROM booking.inbox_messages"))!,
            (long)(await ScalarAsync(connectionString, "SELECT count(*) FROM booking.inbox_test_work"))!);

    private static async Task WaitForBlockedInsertAsync(string connectionString)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        const string blocked =
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE 'INSERT INTO booking.inbox_messages%'
            """;
        while ((long)(await ScalarAsync(connectionString, blocked))! == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The second delivery never waited on the inbox row.");
            await Task.Delay(10);
        }
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
