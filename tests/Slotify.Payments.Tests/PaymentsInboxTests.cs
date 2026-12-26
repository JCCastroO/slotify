using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using OperationResult;
using Slotify.BuildingBlocks.Messaging;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using Slotify.Payments.Application;
using Slotify.Payments.Infrastructure;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PaymentsInboxTests(PostgresFixture postgres)
{
    private const string Consumer = "payments.inbox_test";

    private static readonly DateTimeOffset Now = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider clock = new(Now);

    private readonly Work work = new();

    [Fact]
    public async Task Delivering_the_same_message_twice_runs_the_work_once()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        using var host = await PreparedAsync(connectionString);
        using var duplicates = CollectDuplicates(host);
        await EnqueueAsync(host);

        await Dispatcher(host).RunOnceAsync(default);
        await ExecuteAsync(
            connectionString,
            "UPDATE payments.outbox_messages SET status = 'pending', processed_at = NULL, next_attempt_at = occurred_at");
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(1, work.Runs);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        var measurement = Assert.Single(duplicates.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(Consumer, Assert.Single(measurement.Tags, tag => tag.Key == "consumer").Value);
    }

    [Fact]
    public async Task Work_that_throws_leaves_no_inbox_row_and_a_retry_runs_it_again()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        using var host = await PreparedAsync(connectionString);
        using var duplicates = CollectDuplicates(host);
        await EnqueueAsync(host);
        work.Fails = true;

        await Dispatcher(host).RunOnceAsync(default);
        Assert.Equal((0L, 0L), await CountAsync(connectionString));

        work.Fails = false;
        clock.Advance(TimeSpan.FromMinutes(1));
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(2, work.Runs);
        Assert.Equal((1L, 1L), await CountAsync(connectionString));
        Assert.Empty(duplicates.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task The_migration_creates_the_table_and_its_primary_key()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        using var host = Build(connectionString);
        await host.Services.MigratePaymentsModuleAsync();

        Assert.Equal(1L, await ScalarAsync(connectionString,
            "SELECT count(*) FROM payments.\"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddInboxMessages'"));
        Assert.Equal(
            "message_id uuid NO, consumer character varying(100) NO, processed_at timestamp with time zone NO",
            await ScalarAsync(connectionString,
                """
                SELECT string_agg(
                    concat_ws(' ', column_name, data_type || coalesce('(' || character_maximum_length || ')', ''), is_nullable),
                    ', ' ORDER BY ordinal_position)
                FROM information_schema.columns
                WHERE table_schema = 'payments' AND table_name = 'inbox_messages'
                """));
        Assert.Equal("pk_inbox_messages PRIMARY KEY (message_id, consumer)", await ScalarAsync(connectionString,
            """
            SELECT string_agg(conname || ' ' || pg_get_constraintdef(oid), ', ')
            FROM pg_constraint WHERE conrelid = 'payments.inbox_messages'::regclass AND contype <> 'n'
            """));
        await using var scope = host.Services.CreateAsyncScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.HasPendingModelChanges());
    }

    private async Task<IHost> PreparedAsync(string connectionString)
    {
        var host = Build(connectionString);
        await host.Services.MigratePaymentsModuleAsync();
        await ExecuteAsync(connectionString, "CREATE TABLE payments.inbox_test_work (message_id uuid)");
        return host;
    }

    private IHost Build(string connectionString)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:slotify"] = connectionString;
        builder.Configuration["Payments:Outbox:Enabled"] = "false";
        builder.AddPaymentsModule();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton(work);
        builder.Services.AddIntegrationEvent<PaymentsTestEvent>(PaymentsTestEvent.TypeName);
        builder.Services.AddIntegrationEventConsumer<PaymentsTestEvent, InboxHandler>(Consumer);
        return builder.Build();
    }

    private static async Task EnqueueAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPaymentsOutbox>()
            .Enqueue(new PaymentsTestEvent(Guid.CreateVersion7(), Now.AddMinutes(-1), Guid.NewGuid()));
        await scope.ServiceProvider.GetRequiredService<IPaymentsUnitOfWork>().SaveChangesAsync(default);
    }

    private static MetricCollector<long> CollectDuplicates(IHost host) =>
        new(host.Services.GetRequiredService<IMeterFactory>(), "Slotify.Payments", "slotify.payments.inbox_duplicates_skipped");

    private static OutboxDispatcher<PaymentsOutboxTransactions> Dispatcher(IHost host) =>
        host.Services.GetServices<IHostedService>().OfType<OutboxDispatcher<PaymentsOutboxTransactions>>().Single();

    private static async Task<(long Inbox, long Work)> CountAsync(string connectionString) =>
        ((long)(await ScalarAsync(connectionString, "SELECT count(*) FROM payments.inbox_messages"))!,
            (long)(await ScalarAsync(connectionString, "SELECT count(*) FROM payments.inbox_test_work"))!);

    private static Task ExecuteAsync(string connectionString, string sql) => ScalarAsync(connectionString, sql);

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private sealed class Work
    {
        public int Runs { get; set; }

        public bool Fails { get; set; }
    }

    private sealed class InboxHandler(
        IPaymentsInbox inbox, IPaymentsTransactions transactions, PaymentsDbContext context, Work work)
        : IIntegrationEventHandler<PaymentsTestEvent>
    {
        public async Task HandleAsync(PaymentsTestEvent message, CancellationToken cancellationToken)
        {
            var result = await transactions.ExecuteAsync<bool>(
                async ct =>
                {
                    if (!await inbox.TryAddAsync(message.MessageId, Consumer, ct))
                    {
                        return Result.Success(false);
                    }

                    work.Runs++;
                    await context.Database.ExecuteSqlAsync(
                        $"INSERT INTO payments.inbox_test_work (message_id) VALUES ({message.MessageId})", ct);
                    return work.Fails ? throw new NotSupportedException() : Result.Success(true);
                },
                verifySucceeded: null,
                cancellationToken);

            if (!result.IsSuccess)
            {
                throw new InvalidOperationException("The consumer's transaction was rolled back.");
            }
        }
    }
}
