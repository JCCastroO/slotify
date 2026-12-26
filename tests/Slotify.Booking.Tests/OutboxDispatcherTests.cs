using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;
using static Slotify.Booking.Tests.OutboxDispatcherHarness;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class OutboxDispatcherTests(PostgresFixture postgres)
{
    private const string Secret = "ana@example.com";

    private readonly FakeTimeProvider clock = new(Now);

    private readonly ConsumerProbe probe = new();

    [Fact]
    public async Task A_pending_message_is_delivered_once_and_marked_processed()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        using var host = Build(connectionString, clock, probe);
        var dispatched = Collect(host, "slotify.booking.outbox_dispatched");
        var dispatcher = Dispatcher(host);

        await dispatcher.RunOnceAsync(default);
        clock.Advance(TimeSpan.FromDays(1));
        await dispatcher.RunOnceAsync(default);

        var call = Assert.Single(probe.Calls);
        Assert.Equal(id, call.Message.MessageId);
        Assert.Equal(OutboxTestReason.TooLate, call.Message.Reason);
        var row = await RowAsync(connectionString, id);
        Assert.Equal(("processed", 0, Now), (row.Status, row.Attempts, row.ProcessedAt!.Value));
        var measurement = Assert.Single(dispatched.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(OutboxTestEvent.TypeName, Assert.Single(measurement.Tags, tag => tag.Key == "type").Value);
        Assert.Equal("{message}", dispatched.Instrument!.Unit);
    }

    [Fact]
    public async Task Failures_back_off_1m_5m_15m_1h_6h_and_the_sixth_makes_the_message_dead()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        probe.OnHandle = (_, _, _) => throw new InvalidOperationException(Secret);
        using var host = Build(connectionString, clock, probe);
        var dead = Collect(host, "slotify.booking.outbox_dead");
        var dispatched = Collect(host, "slotify.booking.outbox_dispatched");
        var dispatcher = Dispatcher(host);
        TimeSpan[] delays =
        [
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(6),
        ];

        for (var attempt = 1; attempt <= delays.Length; attempt++)
        {
            await dispatcher.RunOnceAsync(default);

            var row = await RowAsync(connectionString, id);
            Assert.Equal(("pending", attempt), (row.Status, row.Attempts));
            Assert.Equal(clock.GetUtcNow() + delays[attempt - 1], row.NextAttemptAt);
            Assert.Equal("System.InvalidOperationException", row.LastError);

            clock.Advance(delays[attempt - 1] - TimeSpan.FromMilliseconds(1));
            await dispatcher.RunOnceAsync(default);
            Assert.Equal(attempt, probe.Calls.Count);
            clock.Advance(TimeSpan.FromMilliseconds(1));
        }

        Assert.Empty(dead.GetMeasurementSnapshot());
        await dispatcher.RunOnceAsync(default);
        clock.Advance(TimeSpan.FromDays(30));
        await dispatcher.RunOnceAsync(default);

        Assert.Equal(6, probe.Calls.Count);
        var last = await RowAsync(connectionString, id);
        Assert.Equal(("dead", 6), (last.Status, last.Attempts));
        Assert.Null(last.ProcessedAt);
        var measurement = Assert.Single(dead.GetMeasurementSnapshot());
        Assert.Equal(OutboxTestEvent.TypeName, Assert.Single(measurement.Tags, tag => tag.Key == "type").Value);
        Assert.Empty(dispatched.GetMeasurementSnapshot());

        var logs = DispatcherLogs(host);
        var warnings = logs.Where(record => record.Level == LogLevel.Warning).ToArray();
        Assert.Equal(["1", "2", "3", "4", "5", "6"], warnings.Select(record => record.GetStructuredStateValue("Attempt")));
        Assert.All(warnings, record =>
        {
            Assert.Equal(id.ToString(), record.GetStructuredStateValue("MessageId"));
            Assert.Equal(FirstTestHandler.Name, record.GetStructuredStateValue("Consumer"));
            Assert.Equal("System.InvalidOperationException", record.GetStructuredStateValue("ExceptionType"));
        });
        var error = Assert.Single(logs, record => record.Level == LogLevel.Error);
        Assert.Equal(
            ["MessageId", "{OriginalFormat}"],
            error.StructuredState!.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.Equal(id.ToString(), error.GetStructuredStateValue("MessageId"));
    }

    [Theory]
    [InlineData("handler")]
    [InlineData("payload")]
    public async Task No_log_carries_the_payload_the_exception_message_or_the_exception(string failure)
    {
        var connectionString = await MigratedAsync(postgres);
        var bookingId = Guid.NewGuid();
        var reason = failure == "payload" ? Secret : "TooLate";
        var id = await InsertAsync(
            connectionString,
            OutboxTestEvent.TypeName,
            $$"""{"messageId":"{{Guid.CreateVersion7()}}","occurredAt":"2030-05-06T09:00:00Z","bookingId":"{{bookingId}}","reason":"{{reason}}"}""");
        await ExecuteAsync(connectionString, $"UPDATE booking.outbox_messages SET attempts = 5 WHERE id = '{id}'");
        probe.OnHandle = (_, _, _) => throw new InvalidOperationException(Secret, new NotSupportedException(Secret));
        using var host = Build(connectionString, clock, probe);

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal("dead", (await RowAsync(connectionString, id)).Status);
        Assert.Contains(DispatcherLogs(host), record => record.Level == LogLevel.Error);
        Assert.All(Logs(host), record =>
        {
            var text = record.Message + string.Join('|', record.StructuredState?.Select(pair => pair.Value) ?? []);
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain(bookingId.ToString(), text);
            Assert.Null(record.Exception);
        });
    }

    [Fact]
    public async Task All_consumers_are_called_in_their_own_scope_even_when_one_fails()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        var fail = true;
        probe.OnHandle = (consumer, _, _) => fail && consumer == FirstTestHandler.Name
            ? throw new NotSupportedException()
            : Task.CompletedTask;
        using var host = Build(connectionString, clock, probe, twoConsumers: true);
        var dispatched = Collect(host, "slotify.booking.outbox_dispatched");

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([FirstTestHandler.Name, SecondTestHandler.Name], probe.Calls.Select(call => call.Consumer));
        Assert.Equal(2, probe.Calls.Select(call => call.Scope).Distinct().Count());
        var failed = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 1, "System.NotSupportedException"), (failed.Status, failed.Attempts, failed.LastError));
        var warning = Assert.Single(DispatcherLogs(host), record => record.Level == LogLevel.Warning);
        Assert.Equal(FirstTestHandler.Name, warning.GetStructuredStateValue("Consumer"));
        Assert.Empty(dispatched.GetMeasurementSnapshot());

        fail = false;
        clock.Advance(TimeSpan.FromMinutes(1));
        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(4, probe.Calls.Count);
        Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
    }

    [Fact]
    public async Task The_first_failure_is_the_one_kept_as_last_error()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        probe.OnHandle = (consumer, _, _) => consumer == FirstTestHandler.Name
            ? throw new NotSupportedException()
            : throw new InvalidOperationException();
        using var host = Build(connectionString, clock, probe, twoConsumers: true);

        await Dispatcher(host).RunOnceAsync(default);

        var row = await RowAsync(connectionString, id);
        Assert.Equal((1, "System.NotSupportedException"), (row.Attempts, row.LastError));
    }

    [Fact]
    public async Task A_message_without_a_consumer_or_with_an_unknown_type_is_not_claimed()
    {
        var connectionString = await MigratedAsync(postgres);
        var noConsumer = await InsertAsync(connectionString, OtherOutboxTestEvent.TypeName, "{}");
        var unknown = await InsertAsync(connectionString, "booking.from_the_future.v9", "{}");
        using var host = Build(connectionString, clock, probe);
        var pending = Collect(host, "slotify.booking.outbox_pending");
        var due = (await RowAsync(connectionString, noConsumer)).NextAttemptAt;

        Assert.False(await Dispatcher(host).RunOnceAsync(default));
        pending.RecordObservableInstruments();

        foreach (var id in new[] { noConsumer, unknown })
        {
            var row = await RowAsync(connectionString, id);
            Assert.Equal(("pending", 0, due), (row.Status, row.Attempts, row.NextAttemptAt));
        }

        Assert.Equal(2, pending.LastMeasurement!.Value);
        Assert.Empty(pending.LastMeasurement.Tags);
        Assert.Equal("{message}", pending.Instrument!.Unit);
        Assert.Empty(probe.Calls);
    }

    [Fact]
    public async Task The_pending_gauge_reports_nothing_before_the_first_poll_and_the_count_of_the_last_one()
    {
        var connectionString = await MigratedAsync(postgres);
        await SeedAsync(connectionString, 3);
        using var host = Build(connectionString, clock, probe);
        var pending = Collect(host, "slotify.booking.outbox_pending");
        var dispatcher = Dispatcher(host);

        pending.RecordObservableInstruments();
        Assert.Empty(pending.GetMeasurementSnapshot());
        await dispatcher.RunOnceAsync(default);
        pending.RecordObservableInstruments();
        Assert.Equal(3, pending.LastMeasurement!.Value);
        await SeedAsync(connectionString, 2);
        pending.RecordObservableInstruments();
        Assert.Equal(3, pending.LastMeasurement!.Value);
        await dispatcher.RunOnceAsync(default);
        pending.RecordObservableInstruments();
        Assert.Equal(2, pending.LastMeasurement!.Value);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"messageId":"not-a-guid"}""")]
    public async Task A_payload_that_cannot_be_read_is_a_failed_attempt(string payload)
    {
        var connectionString = await MigratedAsync(postgres);
        var id = await InsertAsync(connectionString, OutboxTestEvent.TypeName, payload);
        using var host = Build(connectionString, clock, probe);

        await Dispatcher(host).RunOnceAsync(default);

        var row = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 1, "System.Text.Json.JsonException"), (row.Status, row.Attempts, row.LastError));
        Assert.Equal(Now.AddMinutes(1), row.NextAttemptAt);
        Assert.Empty(probe.Calls);
    }

    [Fact]
    public async Task A_run_claims_at_most_one_batch_and_reports_a_full_one()
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 5);
        using var host = Build(connectionString, clock, probe, settings: ("Booking:Outbox:BatchSize", "2"));
        var dispatcher = Dispatcher(host);

        Assert.True(await dispatcher.RunOnceAsync(default));
        Assert.Equal(ids[..2], probe.DeliveredIds);
        Assert.True(await dispatcher.RunOnceAsync(default));
        Assert.False(await dispatcher.RunOnceAsync(default));
        Assert.Equal(ids, probe.DeliveredIds);
    }

    [Theory]
    [InlineData(45, 2)]
    [InlineData(46, 1)]
    public async Task A_message_is_not_started_without_the_timeout_and_margin_left_on_the_lease(int firstTakes, int delivered)
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 3);
        probe.OnHandle = (_, message, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(message.MessageId == ids[0] ? firstTakes : 1));
            return Task.CompletedTask;
        };
        using var host = Build(connectionString, clock, probe);

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(ids[..delivered], probe.DeliveredIds);
        foreach (var id in ids[delivered..])
        {
            var row = await RowAsync(connectionString, id);
            Assert.Equal(("pending", 0, clock.GetUtcNow()), (row.Status, row.Attempts, row.NextAttemptAt));
        }
    }

    [Fact]
    public async Task The_delivery_timeout_counts_as_a_failure_and_covers_all_consumers()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        var secondSawCancellation = false;
        probe.OnHandle = async (consumer, _, token) =>
        {
            if (consumer == SecondTestHandler.Name)
            {
                secondSawCancellation = token.IsCancellationRequested;
                token.ThrowIfCancellationRequested();
            }

            await Task.Delay(Timeout.Infinite, token);
        };
        using var host = Build(connectionString, clock, probe, twoConsumers: true);

        var run = Dispatcher(host).RunOnceAsync(default);
        await WaitForAsync(() => probe.Calls.Count == 1);
        clock.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await run.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(secondSawCancellation);
        var row = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 1, clock.GetUtcNow().AddMinutes(1)), (row.Status, row.Attempts, row.NextAttemptAt));
        Assert.Equal("System.Threading.Tasks.TaskCanceledException", row.LastError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shutdown_during_a_delivery_releases_it_and_the_rest_without_recording_an_attempt(bool surfacesAsAnotherException)
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 3);
        using var stopping = new CancellationTokenSource();
        probe.OnHandle = async (_, message, token) =>
        {
            if (message.MessageId != ids[1])
            {
                return;
            }

            await stopping.CancelAsync();
            if (surfacesAsAnotherException)
            {
                throw new InvalidOperationException("connection closed while cancelling");
            }

            token.ThrowIfCancellationRequested();
        };
        using var host = Build(connectionString, clock, probe);

        Assert.False(await Dispatcher(host).RunOnceAsync(stopping.Token));

        Assert.Equal("processed", (await RowAsync(connectionString, ids[0])).Status);
        foreach (var id in ids[1..])
        {
            var row = await RowAsync(connectionString, id);
            Assert.Equal(("pending", 0, Now, (string?)null), (row.Status, row.Attempts, row.NextAttemptAt, row.LastError));
        }

        Assert.DoesNotContain(DispatcherLogs(host), record => record.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_delivery_that_finishes_while_stopping_is_still_marked_and_the_rest_is_released()
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 2);
        using var stopping = new CancellationTokenSource();
        probe.OnHandle = (_, _, _) => stopping.CancelAsync();
        using var host = Build(connectionString, clock, probe);

        await Dispatcher(host).RunOnceAsync(stopping.Token);

        Assert.Equal("processed", (await RowAsync(connectionString, ids[0])).Status);
        var released = await RowAsync(connectionString, ids[1]);
        Assert.Equal(("pending", 0, Now), (released.Status, released.Attempts, released.NextAttemptAt));
        Assert.Single(probe.Calls);
    }

    [Fact]
    public async Task Stopping_the_host_releases_the_message_in_flight()
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        probe.OnHandle = (_, _, token) => Task.Delay(Timeout.Infinite, token);
        using var host = Build(connectionString, clock, probe, settings: ("Booking:Outbox:Enabled", "true"));

        await host.StartAsync();
        await WaitForAsync(() => probe.Calls.Count == 1);
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));

        var row = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 0, Now), (row.Status, row.Attempts, row.NextAttemptAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lost_lease_leaves_the_row_to_its_new_owner(bool deliveryFails)
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        await ExecuteAsync(connectionString, $"UPDATE booking.outbox_messages SET attempts = 5 WHERE id = '{id}'");
        probe.OnHandle = async (_, _, _) =>
        {
            await ExecuteAsync(connectionString, $"UPDATE booking.outbox_messages SET next_attempt_at = '2031-01-01Z' WHERE id = '{id}'");
            if (deliveryFails)
            {
                throw new NotSupportedException();
            }
        };
        using var host = Build(connectionString, clock, probe);
        var dispatched = Collect(host, "slotify.booking.outbox_dispatched");
        var dead = Collect(host, "slotify.booking.outbox_dead");

        await Dispatcher(host).RunOnceAsync(default);

        var row = await RowAsync(connectionString, id);
        Assert.Equal(("pending", 5, new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero)), (row.Status, row.Attempts, row.NextAttemptAt));
        Assert.Null(row.ProcessedAt);
        Assert.Empty(dispatched.GetMeasurementSnapshot());
        Assert.Empty(dead.GetMeasurementSnapshot());
        Assert.DoesNotContain(DispatcherLogs(host), record => record.Level == LogLevel.Error);
    }

    [Fact]
    public async Task A_release_leaves_a_row_claimed_by_someone_else_alone()
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 2);
        using var stopping = new CancellationTokenSource();
        probe.OnHandle = async (_, _, token) =>
        {
            await ExecuteAsync(connectionString, $"UPDATE booking.outbox_messages SET next_attempt_at = '2031-01-01Z' WHERE id = '{ids[1]}'");
            await stopping.CancelAsync();
        };
        using var host = Build(connectionString, clock, probe);

        await Dispatcher(host).RunOnceAsync(stopping.Token);

        Assert.Equal(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero), (await RowAsync(connectionString, ids[1])).NextAttemptAt);
    }

    [Theory]
    [InlineData(0, false, "processed", 0, 1, 0)]
    [InlineData(5, true, "dead", 6, 0, 1)]
    [InlineData(0, true, "pending", 1, 0, 0)]
    public async Task A_mark_rerun_after_an_unknown_commit_counts_and_logs_once(
        int attempts, bool deliveryFails, string status, int attemptsAfter, int dispatchedCount, int deadCount)
    {
        var connectionString = await MigratedAsync(postgres);
        var id = (await SeedAsync(connectionString, 1))[0];
        await ExecuteAsync(connectionString, $"UPDATE booking.outbox_messages SET attempts = {attempts} WHERE id = '{id}'");
        probe.OnHandle = (_, _, _) => deliveryFails ? throw new NotSupportedException() : Task.CompletedTask;
        var commits = 0;
        var hook = new CommitHook(committed: commit =>
        {
            commits = commit;
            // The first commit is the claim, the second the mark.
            return commit == 2
                ? throw new PostgresException("connection lost", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure)
                : Task.CompletedTask;
        });
        using var host = Build(connectionString, clock, probe,
            services => services.ConfigureDbContext<BookingDbContext>(options => options.AddInterceptors(hook)));
        var dispatched = Collect(host, "slotify.booking.outbox_dispatched");
        var dead = Collect(host, "slotify.booking.outbox_dead");

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal(3, commits);
        var row = await RowAsync(connectionString, id);
        Assert.Equal((status, attemptsAfter), (row.Status, row.Attempts));
        Assert.Equal(dispatchedCount, Total(dispatched));
        Assert.Equal(deadCount, Total(dead));
        Assert.Equal(deadCount, DispatcherLogs(host).Count(record => record.Level == LogLevel.Error));
        Assert.Single(probe.Calls);
    }

    [Fact]
    public async Task The_claim_and_the_mark_run_through_the_modules_transactions_port_without_verification()
    {
        var connectionString = await MigratedAsync(postgres);
        await SeedAsync(connectionString, 2);
        var calls = new List<bool>();
        using var host = Build(connectionString, clock, probe, services =>
            services.AddScoped<IBookingTransactions>(provider =>
                new RecordingTransactions(provider.GetRequiredService<BookingDbContext>(), calls)));

        await Dispatcher(host).RunOnceAsync(default);

        Assert.Equal([false, false, false], calls);
    }

    [Fact]
    public async Task Two_dispatchers_on_one_database_never_deliver_a_message_twice()
    {
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, 30);
        var (claimLocked, commitClaim) = (NewSignal(), NewSignal());
        var (secondDelivering, finishSecond) = (NewSignal(), NewSignal());
        var hook = new CommitHook(committing: async commit =>
        {
            if (commit == 1)
            {
                claimLocked.SetResult();
                await commitClaim.Task;
            }
        });
        var secondProbe = new ConsumerProbe
        {
            OnHandle = async (_, _, _) =>
            {
                secondDelivering.TrySetResult();
                await finishSecond.Task;
            },
        };
        using var first = Build(connectionString, clock, probe,
            services => services.ConfigureDbContext<BookingDbContext>(options => options.AddInterceptors(hook)));
        using var second = Build(connectionString, clock, secondProbe);

        var firstRun = Task.Run(() => Dispatcher(first).RunOnceAsync(default));
        await claimLocked.Task.WaitAsync(TimeSpan.FromSeconds(20));
        // The first claim holds its row locks, uncommitted: the second must skip them, not wait.
        var secondRun = Task.Run(() => Dispatcher(second).RunOnceAsync(default));
        await secondDelivering.Task.WaitAsync(TimeSpan.FromSeconds(20));
        commitClaim.SetResult();
        await firstRun.WaitAsync(TimeSpan.FromSeconds(20));
        // The second still holds a lease on what it has not delivered yet.
        await Dispatcher(first).RunOnceAsync(default);
        finishSecond.SetResult();
        await secondRun.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(ids[..20], probe.DeliveredIds);
        Assert.Equal(ids[20..], secondProbe.DeliveredIds);
        foreach (var id in ids)
        {
            Assert.Equal("processed", (await RowAsync(connectionString, id)).Status);
        }
    }

    [Fact]
    public async Task Two_running_dispatchers_drain_the_table_delivering_each_message_once()
    {
        const int messages = 200;
        var connectionString = await MigratedAsync(postgres);
        var ids = await SeedAsync(connectionString, messages);
        var otherProbe = new ConsumerProbe();
        var bothStarted = new Barrier(2);
        foreach (var each in new[] { probe, otherProbe })
        {
            var waited = false;
            each.OnHandle = (_, _, _) =>
            {
                if (!waited)
                {
                    waited = true;
                    Assert.True(bothStarted.SignalAndWait(TimeSpan.FromSeconds(20)));
                }

                return Task.CompletedTask;
            };
        }

        (string, string)[] settings = [("Booking:Outbox:Enabled", "true"), ("Booking:Outbox:BatchSize", "7")];
        using var first = Build(connectionString, clock, probe, settings: settings);
        using var second = Build(connectionString, clock, otherProbe, settings: settings);

        await Task.WhenAll(first.StartAsync(), second.StartAsync());
        await WaitForAsync(() => probe.Calls.Count + otherProbe.Calls.Count >= messages);
        await Task.WhenAll(first.StopAsync(), second.StopAsync());

        Assert.NotEmpty(probe.Calls);
        Assert.NotEmpty(otherProbe.Calls);
        Assert.Equal(ids.Order(), probe.DeliveredIds.Concat(otherProbe.DeliveredIds).Order());
    }

    private sealed class RecordingTransactions(BookingDbContext context, List<bool> calls) : IBookingTransactions
    {
        public Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            calls.Add(verifySucceeded is not null);
            return ((IBookingTransactions)context).ExecuteAsync(work, verifySucceeded, cancellationToken);
        }
    }
}
