using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;
using OperationResult;
using Slotify.Booking.Contracts;
using Slotify.Payments.Application;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class ProcessPixWebhookIntegrationTests(PostgresFixture postgres)
{
    private const string Password = "Tr0ub4dor&3-horse";

    private const int Deposit = 1500;

    private static readonly string[] Days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    private sealed record Scenario(
        WebApplicationFactory<Program> Factory,
        HttpClient Client,
        string ConnectionString,
        string ClientToken,
        Guid BookingId,
        string Txid,
        DateTimeOffset ExpiresAt) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private async Task<Scenario> StartAsync(Action<IServiceCollection>? configure = null)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create("Development", connectionString);
        if (configure is not null)
        {
            factory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(configure));
        }

        var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken);
        var deposit = await SendAsync(client, HttpMethod.Post, $"/v1/payments/bookings/{bookingId}/deposit", clientToken);
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);
        var body = await deposit.Content.ReadFromJsonAsync<JsonElement>();
        return new Scenario(
            factory,
            client,
            connectionString,
            clientToken,
            bookingId,
            body.GetProperty("txid").GetString()!,
            body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (url.EndsWith("/bookings", StringComparison.Ordinal))
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    private static async Task<string> TokenAsync(HttpClient client, string email, string role)
    {
        await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password });
        var token = await SignInAsync(client, email);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"/v1/identity/me/roles/{role}", token)).StatusCode);
        return await SignInAsync(client, email);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> BookAsync(HttpClient client, string owner, string clientToken)
    {
        var business = await CreateAsync(client, owner, "/v1/catalog/businesses", new { name = "Acme", timeZone = "America/Sao_Paulo" });
        var root = $"/v1/catalog/businesses/{business}";
        var service = await CreateAsync(client, owner, $"{root}/services", new { name = "Cut", durationMinutes = 60, priceInCents = 5000 });
        var professional = await CreateAsync(client, owner, $"{root}/professionals", new { name = "Maria" });
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/services/{service}", owner)).StatusCode);
        var hours = new { days = Days.Select(day => new { day, intervals = new[] { new { start = "09:00", end = "11:00" } } }) };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/working-hours", owner, hours)).StatusCode);
        var startsAt = $"{DateTime.UtcNow.AddDays(3):yyyy-MM-dd}T09:00:00-03:00";
        return await CreateAsync(client, clientToken, $"/v1/booking/businesses/{business}/bookings", new { serviceId = service, professionalId = professional, startsAt });
    }

    private static async Task<Result> ProcessAsync(Scenario scenario, string eventId, DateTimeOffset paidAt, int amount = Deposit)
    {
        await using var scope = scenario.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new ProcessPixWebhook(eventId, scenario.Txid, amount, paidAt.ToString("O")));
    }

    private static async Task<(string Status, int Version)> RowAsync(Scenario scenario, string sql)
    {
        await using var connection = new NpgsqlConnection(scenario.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var row = (reader.GetString(0), reader.GetInt32(1));
        Assert.False(await reader.ReadAsync());
        return row;
    }

    private static Task<(string Status, int Version)> BookingAsync(Scenario scenario) =>
        RowAsync(scenario, "SELECT status, version FROM booking.bookings");

    private static Task<(string Status, int Version)> ChargeAsync(Scenario scenario) =>
        RowAsync(scenario, "SELECT status, version FROM payments.charges");

    private static async Task<(long Total, long Processed)> EventsAsync(Scenario scenario)
    {
        await using var connection = new NpgsqlConnection(scenario.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*), count(processed_at) FROM payments.webhook_events", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static MetricCollector<long> Collect(Scenario scenario, string instrument) =>
        new(scenario.Factory.Services.GetRequiredService<IMeterFactory>(), PaymentsMetrics.MeterName, instrument);

    private static string[] Tags(MetricCollector<long> collector, string tag) =>
        [.. collector.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags[tag]!)];

    [Fact]
    public async Task The_same_event_sent_10_times_at_once_confirms_the_booking_once()
    {
        const int senders = 10;
        var gate = new Gate(senders);
        await using var scenario = await StartAsync(services => Gated(services, gate));
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var paidAt = DateTimeOffset.UtcNow;

        var results = await Task.WhenAll(Enumerable.Range(0, senders)
            .Select(_ => Task.Run(() => ProcessAsync(scenario, "evt-1", paidAt))));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(1, gate.Answers.Count(answer => answer == ConfirmPaidResult.Confirmed));
        Assert.Equal(senders - 1, gate.Answers.Count(answer => answer == ConfirmPaidResult.AlreadyConfirmed));
        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("paid", 2), await ChargeAsync(scenario));
        Assert.Equal((1L, 1L), await EventsAsync(scenario));
        var outcomes = Tags(received, PaymentsMetrics.OutcomeTag);
        Assert.Equal(senders, outcomes.Length);
        Assert.Equal(senders - 1, outcomes.Count(outcome => outcome == "already_processed"));
        Assert.Single(outcomes, outcome => outcome is "confirmed" or "already_confirmed");
    }

    [Fact]
    public async Task Different_events_for_one_charge_sent_at_once_change_it_once()
    {
        const int senders = 10;
        var gate = new Gate(senders);
        await using var scenario = await StartAsync(services => Gated(services, gate));
        var paidAt = DateTimeOffset.UtcNow;

        var results = await Task.WhenAll(Enumerable.Range(0, senders)
            .Select(i => Task.Run(() => ProcessAsync(scenario, $"evt-{i}", paidAt))));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("paid", 2), await ChargeAsync(scenario));
        Assert.Equal(((long)senders, (long)senders), await EventsAsync(scenario));
    }

    [Fact]
    public async Task A_retry_finishes_work_that_failed_between_the_booking_and_the_payments_commit()
    {
        var fault = new Fault();
        await using var scenario = await StartAsync(services => services.AddScoped<IWebhookEvents>(provider =>
            new FaultyWebhookEvents(new WebhookEvents(provider.GetRequiredService<PaymentsDbContext>()), fault)));
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var paidAt = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<InjectedFaultException>(() => ProcessAsync(scenario, "evt-1", paidAt));

        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("pending", 1), await ChargeAsync(scenario));
        Assert.Equal((0L, 0L), await EventsAsync(scenario));
        Assert.Empty(received.GetMeasurementSnapshot());

        var retry = await ProcessAsync(scenario, "evt-1", paidAt);

        Assert.True(retry.IsSuccess);
        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("paid", 2), await ChargeAsync(scenario));
        Assert.Equal((1L, 1L), await EventsAsync(scenario));
        Assert.Equal(["already_confirmed"], Tags(received, PaymentsMetrics.OutcomeTag));
    }

    [Fact]
    public async Task A_late_payment_refunds_the_charge_and_never_revives_the_booking()
    {
        await using var scenario = await StartAsync();
        var refunds = Collect(scenario, PaymentsMetrics.RefundsSimulatedName);

        var late = await ProcessAsync(scenario, "evt-1", scenario.ExpiresAt.AddSeconds(1));
        var inTime = await ProcessAsync(scenario, "evt-2", DateTimeOffset.UtcNow);

        Assert.True(late.IsSuccess);
        Assert.True(inTime.IsSuccess);
        Assert.Equal(("expired", 2), await BookingAsync(scenario));
        Assert.Equal(("refunded", 2), await ChargeAsync(scenario));
        Assert.Equal((2L, 2L), await EventsAsync(scenario));
        Assert.Equal(["too_late"], Tags(refunds, PaymentsMetrics.ReasonTag));
    }

    [Fact]
    public async Task A_payment_at_the_expiry_instant_confirms_the_booking()
    {
        await using var scenario = await StartAsync();

        var result = await ProcessAsync(scenario, "evt-1", scenario.ExpiresAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("paid", 2), await ChargeAsync(scenario));
    }

    [Fact]
    public async Task A_payment_for_a_cancelled_booking_is_refunded()
    {
        await using var scenario = await StartAsync();
        await CancelAsync(scenario);
        var refunds = Collect(scenario, PaymentsMetrics.RefundsSimulatedName);

        var result = await ProcessAsync(scenario, "evt-1", DateTimeOffset.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.Equal(("cancelled", 2), await BookingAsync(scenario));
        Assert.Equal(("refunded", 2), await ChargeAsync(scenario));
        Assert.Equal(["not_pending"], Tags(refunds, PaymentsMetrics.ReasonTag));
    }

    [Fact]
    public async Task A_second_event_after_a_paid_booking_was_cancelled_keeps_the_charge_paid()
    {
        await using var scenario = await StartAsync();
        await ProcessAsync(scenario, "evt-1", DateTimeOffset.UtcNow);
        await CancelAsync(scenario);
        var refunds = Collect(scenario, PaymentsMetrics.RefundsSimulatedName);

        var result = await ProcessAsync(scenario, "evt-2", DateTimeOffset.UtcNow);

        Assert.True(result.IsSuccess);
        Assert.Equal(("cancelled", 3), await BookingAsync(scenario));
        Assert.Equal(("paid", 2), await ChargeAsync(scenario));
        Assert.Equal((2L, 2L), await EventsAsync(scenario));
        Assert.Empty(refunds.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task A_wrong_amount_does_not_confirm_and_a_later_right_amount_does()
    {
        await using var scenario = await StartAsync();

        var wrong = await ProcessAsync(scenario, "evt-1", DateTimeOffset.UtcNow, Deposit - 1);

        Assert.True(wrong.IsSuccess);
        Assert.Equal(("pending", 1), await BookingAsync(scenario));
        Assert.Equal(("amount_mismatch", 2), await ChargeAsync(scenario));

        var right = await ProcessAsync(scenario, "evt-2", DateTimeOffset.UtcNow);

        Assert.True(right.IsSuccess);
        Assert.Equal(("confirmed", 2), await BookingAsync(scenario));
        Assert.Equal(("paid", 3), await ChargeAsync(scenario));
        Assert.Equal((2L, 2L), await EventsAsync(scenario));
    }

    [Fact]
    public async Task The_same_wrong_amount_event_sent_10_times_at_once_is_applied_once()
    {
        const int senders = 10;
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var paidAt = DateTimeOffset.UtcNow;

        Task<Result[]> sending;
        await using (var connection = new NpgsqlConnection(scenario.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using (var hold = new NpgsqlCommand("SELECT 1 FROM payments.charges FOR NO KEY UPDATE", connection))
            {
                await hold.ExecuteNonQueryAsync();
            }

            // All of them pass the unlocked duplicate check before any of them can record the event.
            sending = Task.WhenAll(Enumerable.Range(0, senders)
                .Select(_ => Task.Run(() => ProcessAsync(scenario, "evt-1", paidAt, Deposit - 1))));
            await WaitForLockWaitersAsync(scenario, senders);
            await transaction.CommitAsync();
        }

        var results = await sending.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(("pending", 1), await BookingAsync(scenario));
        Assert.Equal(("amount_mismatch", 2), await ChargeAsync(scenario));
        Assert.Equal((1L, 1L), await EventsAsync(scenario));
        var outcomes = Tags(received, PaymentsMetrics.OutcomeTag);
        Assert.Equal(senders, outcomes.Length);
        Assert.Single(outcomes, outcome => outcome == "amount_mismatch");
        Assert.Equal(senders - 1, outcomes.Count(outcome => outcome == "already_processed"));
    }

    private static async Task WaitForLockWaitersAsync(Scenario scenario, int expected)
    {
        await using var connection = new NpgsqlConnection(scenario.ConnectionString);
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

    private static async Task CancelAsync(Scenario scenario)
    {
        var response = await SendAsync(scenario.Client, HttpMethod.Post, $"/v1/booking/bookings/{scenario.BookingId}/cancel", scenario.ClientToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static void Gated(IServiceCollection services, Gate gate)
    {
        var real = services.Single(descriptor => descriptor.ServiceType == typeof(IBookingDepositContract)).ImplementationType!;
        services.AddScoped<IBookingDepositContract>(provider =>
            new GatedContract((IBookingDepositContract)ActivatorUtilities.CreateInstance(provider, real), gate));
    }

    private sealed class Gate(int participants)
    {
        private readonly TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly List<ConfirmPaidResult> answers = [];

        private int arrived;

        public IReadOnlyList<ConfirmPaidResult> Answers => answers;

        public Task ArriveAsync()
        {
            if (Interlocked.Increment(ref arrived) == participants)
            {
                open.SetResult();
            }

            return open.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        public void Record(ConfirmPaidResult answer)
        {
            lock (answers)
            {
                answers.Add(answer);
            }
        }
    }

    private sealed class GatedContract(IBookingDepositContract inner, Gate gate) : IBookingDepositContract
    {
        public Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken) =>
            inner.GetDepositInfoAsync(bookingId, clientId, cancellationToken);

        public async Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken)
        {
            await gate.ArriveAsync();
            var answer = await inner.ConfirmPaidAsync(bookingId, paidAt, cancellationToken);
            gate.Record(answer);
            return answer;
        }
    }

    private sealed class Fault
    {
        private int remaining = 1;

        public bool Take() => Interlocked.Exchange(ref remaining, 0) == 1;
    }

    private sealed class InjectedFaultException : Exception;

    private sealed class FaultyWebhookEvents(IWebhookEvents inner, Fault fault) : IWebhookEvents
    {
        public Task<bool> TryRecordAsync(string eventId, string txid, DateTimeOffset receivedAt, CancellationToken cancellationToken) =>
            inner.TryRecordAsync(eventId, txid, receivedAt, cancellationToken);

        public Task<bool> IsProcessedAsync(string eventId, CancellationToken cancellationToken) =>
            inner.IsProcessedAsync(eventId, cancellationToken);

        public Task<bool> MarkProcessedAsync(string eventId, DateTimeOffset processedAt, CancellationToken cancellationToken) =>
            fault.Take() ? throw new InjectedFaultException() : inner.MarkProcessedAsync(eventId, processedAt, cancellationToken);
    }
}
