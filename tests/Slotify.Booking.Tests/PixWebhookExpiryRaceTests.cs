using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Slotify.Booking.Application;
using Slotify.Booking.Contracts;
using Slotify.Booking.Infrastructure;
using Xunit.Abstractions;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

// The signed webhook over HTTP against the real expiry job, on one booking row.
[Collection(PostgresCollection.Name)]
public class PixWebhookExpiryRaceTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private const string PaymentsMeter = "Slotify.Payments";

    private const int Deposit = 1500;

    public enum First
    {
        Webhook,
        Job,
    }

    private sealed record Charged(Guid BookingId, string Txid, DateTimeOffset ExpiresAt);

    private sealed record Ending(
        string Booking,
        int BookingVersion,
        string Charge,
        int ChargeVersion,
        DateTimeOffset? PaidAt,
        long Events,
        long Processed);

    [Theory]
    [InlineData(First.Webhook, 1)]
    [InlineData(First.Job, 1)]
    [InlineData(First.Webhook, 10)]
    [InlineData(First.Job, 10)]
    public async Task At_the_deadline_whoever_reaches_the_booking_row_first_wins(First first, int copies)
    {
        await using var race = await StartAsync();
        var charged = await race.ChargeAsync(0);
        race.Clock.SetUtcNow(charged.ExpiresAt);

        await race.RunInOrderAsync(charged, first, copies, paidAt: charged.ExpiresAt);

        var expected = first == First.Webhook
            ? new Ending("confirmed", 2, "paid", 2, charged.ExpiresAt, 1, 1)
            : new Ending("expired", 2, "refunded", 2, charged.ExpiresAt, 1, 1);
        Assert.Equal(expected, await race.ReadAsync(charged));
        if (first == First.Webhook)
        {
            race.AssertMeasurements(copies, ["confirmed", "already_confirmed"], refund: null, expiredByJob: 0);
        }
        else
        {
            race.AssertMeasurements(copies, ["refunded_not_pending"], refund: "not_pending", expiredByJob: 1);
        }
    }

    [Theory]
    [InlineData(First.Webhook, "refunded_too_late", "too_late", 0)]
    [InlineData(First.Job, "refunded_not_pending", "not_pending", 1)]
    public async Task A_late_payment_is_refunded_once_in_either_order(First first, string outcome, string reason, int expiredByJob)
    {
        await using var race = await StartAsync();
        var charged = await race.ChargeAsync(0);
        var paidAt = charged.ExpiresAt.AddSeconds(1);
        race.Clock.SetUtcNow(paidAt);

        await race.RunInOrderAsync(charged, first, copies: 1, paidAt);

        Assert.Equal(new Ending("expired", 2, "refunded", 2, paidAt, 1, 1), await race.ReadAsync(charged));
        race.AssertMeasurements(1, [outcome], reason, expiredByJob);
    }

    [Theory]
    [InlineData(1, 30)]
    [InlineData(5, 15)]
    public async Task The_webhook_racing_the_job_never_leaves_a_paid_expired_booking_without_a_refund(int copies, int iterations)
    {
        var gate = new ConfirmGate();
        await using var race = await StartAsync(gate);
        var confirmed = 0;

        for (var i = 0; i < iterations; i++)
        {
            var charged = await race.ChargeAsync(i);
            race.Clock.SetUtcNow(charged.ExpiresAt);
            race.StartMeasuring();
            gate.Arm(copies);

            var webhooks = race.SendAsync(charged, $"evt-{i}", charged.ExpiresAt, copies);
            await gate.AllArrived;
            var job = Task.Run(async () =>
            {
                await gate.Released;
                await race.RunJobAsync();
            });
            gate.Release();
            await Task.WhenAll(webhooks, job).WaitAsync(TimeSpan.FromSeconds(30));

            var ending = await race.ReadAsync(charged);
            if (ending.Booking == "confirmed")
            {
                confirmed++;
                Assert.Equal(new Ending("confirmed", 2, "paid", 2, charged.ExpiresAt, 1, 1), ending);
                race.AssertMeasurements(copies, ["confirmed", "already_confirmed"], refund: null, expiredByJob: 0);
            }
            else
            {
                Assert.Equal(new Ending("expired", 2, "refunded", 2, charged.ExpiresAt, 1, 1), ending);
                race.AssertMeasurements(copies, ["refunded_not_pending"], refund: "not_pending", expiredByJob: 1);
            }
        }

        // Which side wins here is up to the scheduler, so the tally is only reported.
        output.WriteLine($"webhook won {confirmed}, job won {iterations - confirmed}");
    }

    private async Task<Race> StartAsync(ConfirmGate? gate = null)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var factory = ApiFactory.Create("Development", connectionString).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:PixWebhook:PermitLimit", "10000");
            builder.ConfigureLogging(logging => logging.AddFakeLogging());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                if (gate is not null)
                {
                    var real = services.Single(descriptor => descriptor.ServiceType == typeof(IBookingDepositContract)).ImplementationType!;
                    services.AddScoped<IBookingDepositContract>(provider =>
                        new GatedContract((IBookingDepositContract)ActivatorUtilities.CreateInstance(provider, real), gate));
                }
            });
        });
        var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        return new Race(factory, client, connectionString, clock, scenario, clientToken);
    }

    private sealed class Race(
        WebApplicationFactory<Program> factory,
        HttpClient client,
        string connectionString,
        FakeTimeProvider clock,
        Scenario scenario,
        string clientToken) : IAsyncDisposable
    {
        private MetricCollector<long>? outcomes;

        private MetricCollector<long>? refunds;

        private MetricCollector<long>? expired;

        public FakeTimeProvider Clock => clock;

        public async ValueTask DisposeAsync()
        {
            StopMeasuring();
            client.Dispose();
            await factory.DisposeAsync();
        }

        public async Task<Charged> ChargeAsync(int day)
        {
            var startsAt = $"{DateTime.UtcNow.AddDays(3 + day):yyyy-MM-dd}T09:00:00-03:00";
            var booking = await CreateAsync(client, clientToken, Url(scenario.Business), Body(scenario, startsAt));
            var response = await CreateBookingEndpointTests.SendAsync(client, HttpMethod.Post, $"/v1/payments/bookings/{booking}/deposit", clientToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var deposit = await response.Content.ReadFromJsonAsync<JsonElement>();
            return new Charged(booking, deposit.GetProperty("txid").GetString()!, deposit.GetProperty("expiresAt").GetDateTimeOffset());
        }

        public async Task RunInOrderAsync(Charged charged, First first, int copies, DateTimeOffset paidAt)
        {
            StartMeasuring();
            Task webhooks;
            Task job;
            await using (var connection = new NpgsqlConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();
                await using (var hold = new NpgsqlCommand($"SELECT 1 FROM booking.bookings WHERE id = '{charged.BookingId}' FOR NO KEY UPDATE", connection))
                {
                    await hold.ExecuteNonQueryAsync();
                }

                // Row lock waiters are served in arrival order, so the one that queues first wins.
                if (first == First.Webhook)
                {
                    webhooks = SendAsync(charged, "evt-1", paidAt, copies);
                    await WaitForLockWaitersAsync(copies);
                    job = Task.Run(RunJobAsync);
                }
                else
                {
                    job = Task.Run(RunJobAsync);
                    await WaitForLockWaitersAsync(1);
                    webhooks = SendAsync(charged, "evt-1", paidAt, copies);
                }

                await WaitForLockWaitersAsync(copies + 1);
                await transaction.CommitAsync();
            }

            await Task.WhenAll(webhooks, job).WaitAsync(TimeSpan.FromSeconds(30));
        }

        public Task SendAsync(Charged charged, string eventId, DateTimeOffset paidAt, int copies)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                eventId,
                txid = charged.Txid,
                amountInCents = Deposit,
                paidAt = paidAt.ToString("O", CultureInfo.InvariantCulture),
            });
            var timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(ApiFactory.TestWebhookSecret),
                (byte[])[.. Encoding.ASCII.GetBytes($"{timestamp}."), .. body]));

            return Task.WhenAll(Enumerable.Range(0, copies).Select(_ => Task.Run(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/webhooks/pix") { Content = new ByteArrayContent(body) };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                request.Headers.Add("X-Timestamp", timestamp);
                request.Headers.Add("X-Signature", signature);
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            })));
        }

        public async Task RunJobAsync()
        {
            var job = factory.Services.GetServices<IHostedService>().OfType<ExpireOverdueBookingsService>().Single();
            await job.RunOnceAsync(default);
        }

        public void StartMeasuring()
        {
            StopMeasuring();
            var meters = factory.Services.GetRequiredService<IMeterFactory>();
            outcomes = new(meters, PaymentsMeter, "slotify.payments.webhooks_received");
            refunds = new(meters, PaymentsMeter, "slotify.payments.refunds_simulated");
            expired = new(meters, BookingMetrics.MeterName, BookingMetrics.BookingsExpiredName);

            // Drops the expected errors of the first migration.
            factory.Services.GetFakeLogCollector().Clear();
        }

        public void AssertMeasurements(int copies, string[] applied, string? refund, int expiredByJob)
        {
            var received = outcomes!.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags["outcome"]!).ToList();
            Assert.Equal(copies, received.Count);
            Assert.Equal(copies - 1, received.Count(outcome => outcome == "already_processed"));
            Assert.Single(received, outcome => applied.Contains(outcome));
            Assert.Equal(
                refund is null ? [] : [refund],
                refunds!.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags["reason"]!));
            Assert.Equal(expiredByJob, expired!.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
            // The job logs and swallows its own failures.
            Assert.DoesNotContain(factory.Services.GetFakeLogCollector().GetSnapshot(), record => record.Level >= LogLevel.Error);
        }

        public async Task<Ending> ReadAsync(Charged charged)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                """
                SELECT b.status, b.version, c.status, c.version, c.paid_at,
                       (SELECT count(*) FROM payments.webhook_events e WHERE e.txid = c.txid),
                       (SELECT count(processed_at) FROM payments.webhook_events e WHERE e.txid = c.txid)
                FROM booking.bookings b JOIN payments.charges c ON c.booking_id = b.id
                WHERE b.id = @id
                """,
                connection);
            command.Parameters.AddWithValue("id", charged.BookingId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            var ending = new Ending(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : new DateTimeOffset(reader.GetDateTime(4), TimeSpan.Zero),
                reader.GetInt64(5),
                reader.GetInt64(6));
            Assert.False(await reader.ReadAsync());
            return ending;
        }

        private async Task WaitForLockWaitersAsync(int expected)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
                connection);
            var deadline = DateTime.UtcNow.AddSeconds(20);
            long waiting;
            do
            {
                await Task.Delay(20);
                waiting = (long)(await command.ExecuteScalarAsync())!;
            }
            while (waiting < expected && DateTime.UtcNow < deadline);

            Assert.Equal(expected, waiting);
        }

        private void StopMeasuring()
        {
            outcomes?.Dispose();
            refunds?.Dispose();
            expired?.Dispose();
        }
    }

    private sealed class ConfirmGate
    {
        private TaskCompletionSource arrived = null!;

        private TaskCompletionSource released = null!;

        private int missing;

        public Task AllArrived => arrived.Task.WaitAsync(TimeSpan.FromSeconds(30));

        public Task Released => released.Task;

        public void Arm(int participants)
        {
            arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            missing = participants;
        }

        public Task ArriveAsync()
        {
            if (Interlocked.Decrement(ref missing) == 0)
            {
                arrived.SetResult();
            }

            return released.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        public void Release() => released.SetResult();
    }

    private sealed class GatedContract(IBookingDepositContract inner, ConfirmGate gate) : IBookingDepositContract
    {
        public Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken) =>
            inner.GetDepositInfoAsync(bookingId, clientId, cancellationToken);

        public async Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken)
        {
            await gate.ArriveAsync();
            return await inner.ConfirmPaidAsync(bookingId, paidAt, cancellationToken);
        }
    }
}
