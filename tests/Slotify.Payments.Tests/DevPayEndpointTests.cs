using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Npgsql;
using OperationResult;
using Slotify.Payments.Application;
using Swashbuckle.AspNetCore.Swagger;
using Webhook = Slotify.Payments.Tests.PixWebhookEndpointTests;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class DevPayEndpointTests(PostgresFixture postgres)
{
    private const string HttpClientName = "pix-dev-webhook";

    private const string DevRoute = "/v1/payments/dev/pix/{txid}/pay";

    private const string WebhookRoute = "/v1/payments/webhooks/pix";

    private const int Deposit = 1500;

    private static readonly State Untouched = new("pending", 1, "pending", 1, 0);

    private static readonly State Paid = new("confirmed", 2, "paid", 2, 1);

    private static string Pay(string txid) => $"/v1/payments/dev/pix/{txid}/pay";

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Outside_development_the_route_is_404(string environment)
    {
        await using var factory = ApiFactory.Create(environment);
        using var client = factory.CreateClient();

        var response = await client.PostAsync(Pay(new string('a', 32)), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("payments.not_found.charge", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Development", true)]
    public async Task The_route_is_mapped_listed_and_registered_only_in_development(string environment, bool expected)
    {
        var connectionString = expected ? await postgres.CreateDatabaseAsync() : null;
        await using var factory = ApiFactory.Create(environment, connectionString);
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();

        var routes = factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText).ToList();
        var paths = factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1").Paths.Keys;
        var handler = scope.ServiceProvider.GetService<IRequestHandler<PrepareDevPixPayment, Result<DevPixWebhook>>>();

        Assert.Contains(WebhookRoute, routes);
        Assert.Contains(WebhookRoute, paths);
        Assert.Equal(expected, routes.Contains(DevRoute));
        Assert.Equal(expected, paths.Contains(DevRoute));
        Assert.Equal(expected, handler is not null);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_in_development()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty(DevRoute).GetProperty("post");
        Assert.Contains("Development", operation.GetProperty("description").GetString());
        Assert.False(operation.TryGetProperty("security", out _));
        Assert.False(operation.TryGetProperty("requestBody", out _));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404", "413", "429", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }

    [Fact]
    public async Task Paying_sends_a_signed_event_to_the_webhook_route_and_confirms_the_booking()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var before = DateTimeOffset.UtcNow;

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(200, result.GetProperty("status").GetInt32());
        var eventId = result.GetProperty("eventId").GetString()!;
        Assert.True(Guid.TryParse(eventId, out var parsed) && parsed != Guid.Empty);

        var sent = Assert.Single(scenario.Outbound.Sent);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("http://localhost" + WebhookRoute, sent.Uri.ToString());
        Assert.Matches("^[0-9]+$", sent.Timestamp);
        Assert.Matches("^[0-9a-f]{64}$", sent.Signature);
        using var body = JsonDocument.Parse(sent.Body);
        Assert.Equal(eventId, body.RootElement.GetProperty("eventId").GetString());
        Assert.Equal(scenario.Txid, body.RootElement.GetProperty("txid").GetString());
        Assert.Equal(Deposit, body.RootElement.GetProperty("amountInCents").GetInt32());
        Assert.InRange(body.RootElement.GetProperty("paidAt").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);

        Assert.Equal(Paid, await StateAsync(scenario));
        Assert.Equal([eventId], await ProcessedEventsAsync(scenario));
        Assert.Equal(["confirmed"], Tags(received));
    }

    [Fact]
    public async Task Paying_again_sends_a_new_event_that_changes_nothing()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);

        var first = await scenario.Client.PostAsync(Pay(scenario.Txid), null);
        var second = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.NotEqual(await EventIdAsync(first), await EventIdAsync(second));
        Assert.Equal(Paid with { Processed = 2 }, await StateAsync(scenario));
        Assert.Equal(["confirmed", "already_processed"], Tags(received));
    }

    [Theory]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("not-a-txid")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task An_unknown_txid_returns_404_and_sends_nothing(string txid)
    {
        await using var scenario = await StartAsync();

        var response = await scenario.Client.PostAsync(Pay(txid), null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("payments.not_found.charge", await Webhook.CodeAsync(response));
        Assert.Empty(scenario.Outbound.Sent);
        Assert.Equal(Untouched, await StateAsync(scenario));
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("body")]
    public async Task The_webhook_verifies_the_signature_and_its_401_is_passed_on(string tampered)
    {
        await using var scenario = await StartAsync();
        scenario.Outbound.Tamper = async request =>
        {
            if (tampered == "signature")
            {
                request.Headers.Remove("X-Signature");
                request.Headers.Add("X-Signature", new string('0', 64));
            }
            else
            {
                var bytes = await request.Content!.ReadAsByteArrayAsync();
                request.Content = new ByteArrayContent([.. bytes, (byte)' ']);
            }
        };

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "payments.unauthorized.invalid_signature");
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Equal(Untouched, await StateAsync(scenario));
    }

    [Fact]
    public async Task The_webhook_body_limit_answer_is_passed_on()
    {
        await using var scenario = await StartAsync();
        scenario.Outbound.Tamper = request =>
        {
            request.Content = new ByteArrayContent(new byte[(16 * 1024) + 1]);
            return Task.CompletedTask;
        };

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "bad_request");
    }

    [Fact]
    public async Task The_webhook_rate_limit_applies_and_its_429_is_passed_on_without_a_retry()
    {
        await using var scenario = await StartAsync(("RateLimiting:PixWebhook:PermitLimit", "1"));

        var first = await scenario.Client.PostAsync(Pay(scenario.Txid), null);
        var second = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertProblemAsync(second, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.InRange(int.Parse(Assert.Single(second.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        Assert.Equal(2, scenario.Outbound.Sent.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_transient_looking_webhook_error_is_passed_on_after_a_single_attempt(HttpStatusCode status)
    {
        await using var scenario = await StartAsync();
        scenario.Outbound.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(status));

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Single(scenario.Outbound.Sent);
    }

    [Fact]
    public async Task A_redirect_is_not_a_success()
    {
        await using var scenario = await StartAsync();
        scenario.Outbound.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TemporaryRedirect));

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task An_unreachable_webhook_returns_500_without_internal_details()
    {
        await using var scenario = await StartAsync();
        scenario.Outbound.Answer = (_, _) => throw new HttpRequestException("connection refused by 10.0.0.1");

        var response = await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "unexpected");
        Assert.DoesNotContain("10.0.0.1", await response.Content.ReadAsStringAsync());
        Assert.Single(scenario.Outbound.Sent);
    }

    [Fact]
    public async Task Cancelling_the_request_cancels_the_webhook_call()
    {
        await using var scenario = await StartAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Outbound.Answer = async (_, token) =>
        {
            token.Register(() => cancelled.TrySetResult());
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        using var cancellation = new CancellationTokenSource();

        var call = scenario.Client.PostAsync(Pay(scenario.Txid), null, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Neither_the_secret_nor_the_signature_is_logged()
    {
        var logs = new CapturingLoggerProvider();
        await using var scenario = await StartAsync(logs: logs);

        await scenario.Client.PostAsync(Pay(scenario.Txid), null);

        var signature = Assert.Single(scenario.Outbound.Sent).Signature;
        Assert.Contains(logs.Messages, message => message.Contains("finished with outcome", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(signature, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logs.Messages, message => message.Contains(ApiFactory.TestWebhookSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Over_real_sockets_paying_reaches_the_webhook_of_the_same_application()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var port = Webhook.FreePort();
        await using var factory = ApiFactory.Create("Development", connectionString)
            .WithWebHostBuilder(builder => builder.UseSetting("urls", $"http://127.0.0.1:{port}"));
        factory.UseKestrel();
        factory.StartServer();
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var txid = await DepositAsync(client);

        var response = await client.PostAsync(Pay(txid), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Paid, await StateAsync(connectionString));
    }

    private static async Task<string> DepositAsync(HttpClient client)
    {
        var owner = await Webhook.TokenAsync(client, "ana@example.com", "owner");
        var token = await Webhook.TokenAsync(client, "bruno@example.com", "client");
        var booking = await Webhook.BookAsync(client, owner, token);
        var deposit = await Webhook.SendAsync(client, HttpMethod.Post, $"/v1/payments/bookings/{booking}/deposit", token);
        Assert.Equal(HttpStatusCode.OK, deposit.StatusCode);
        return (await deposit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("txid").GetString()!;
    }

    private async Task<Scenario> StartAsync((string Key, string Value)? setting = null, ILoggerProvider? logs = null)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var outbound = new Outbound();
        WebApplicationFactory<Program> factory = null!;
        factory = ApiFactory.Create("Development", connectionString).WithWebHostBuilder(builder =>
        {
            if (setting is var (key, value))
            {
                builder.UseSetting(key, value);
            }

            if (logs is not null)
            {
                builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)
                    .AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace));
            }

            builder.ConfigureTestServices(services => services.AddHttpClient(HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new OutboundHandler(outbound, factory.Server.CreateHandler())));
        });
        var client = factory.CreateClient();
        return new Scenario(factory, client, connectionString, await DepositAsync(client), outbound);
    }

    private static async Task<string> EventIdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("eventId").GetString()!;

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, await Webhook.CodeAsync(response));
    }

    private static MetricCollector<long> Collect(Scenario scenario, string instrument) =>
        new(scenario.Factory.Services.GetRequiredService<IMeterFactory>(), PaymentsMetrics.MeterName, instrument);

    private static string[] Tags(MetricCollector<long> collector) =>
        [.. collector.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags[PaymentsMetrics.OutcomeTag]!)];

    private static Task<State> StateAsync(Scenario scenario) => StateAsync(scenario.ConnectionString);

    private static async Task<State> StateAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT b.status, b.version, c.status, c.version,
                   (SELECT count(processed_at) FROM payments.webhook_events)
            FROM booking.bookings b CROSS JOIN payments.charges c
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new State(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt64(4));
    }

    private static async Task<string[]> ProcessedEventsAsync(Scenario scenario)
    {
        await using var connection = new NpgsqlConnection(scenario.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT event_id FROM payments.webhook_events WHERE processed_at IS NOT NULL", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var events = new List<string>();
        while (await reader.ReadAsync())
        {
            events.Add(reader.GetString(0));
        }

        return [.. events];
    }

    private sealed record State(string Booking, int BookingVersion, string Charge, int ChargeVersion, long Processed);

    private sealed record Scenario(
        WebApplicationFactory<Program> Factory,
        HttpClient Client,
        string ConnectionString,
        string Txid,
        Outbound Outbound) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private sealed record SentRequest(HttpMethod Method, Uri Uri, string Timestamp, string Signature, byte[] Body);

    private sealed class Outbound
    {
        public ConcurrentQueue<SentRequest> Sent { get; } = new();

        public Func<HttpRequestMessage, Task>? Tamper { get; set; }

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Answer { get; set; }
    }

    private sealed class OutboundHandler(Outbound outbound, HttpMessageHandler server) : DelegatingHandler(server)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            outbound.Sent.Enqueue(new SentRequest(
                request.Method,
                request.RequestUri!,
                request.Headers.GetValues("X-Timestamp").Single(),
                request.Headers.GetValues("X-Signature").Single(),
                await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            if (outbound.Tamper is { } tamper)
            {
                await tamper(request);
            }

            return outbound.Answer is { } answer
                ? await answer(request, cancellationToken)
                : await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(Messages);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }
}
