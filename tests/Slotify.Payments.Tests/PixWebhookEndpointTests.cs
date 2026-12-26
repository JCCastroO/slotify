using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;
using Slotify.Payments.Application;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PixWebhookEndpointTests(PostgresFixture postgres)
{
    private const string Url = "/v1/payments/webhooks/pix";

    private const string Password = "Tr0ub4dor&3-horse";

    private const int Deposit = 1500;

    private const int BodyLimit = 16 * 1024;

    private static readonly string[] Days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    private sealed record State(string Booking, int BookingVersion, string Charge, int ChargeVersion, long Events, long Processed);

    private static readonly State Untouched = new("pending", 1, "pending", 1, 0, 0);

    private static readonly State Paid = new("confirmed", 2, "paid", 2, 1, 1);

    private sealed record Scenario(
        WebApplicationFactory<Program> Factory,
        HttpClient Client,
        string ConnectionString,
        string Txid,
        DateTimeOffset ExpiresAt) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_valid_event_returns_200_with_an_empty_body_and_confirms_the_booking_once()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var body = Body(scenario, "evt-1", paidAt: DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3)));

        var response = await scenario.Client.SendAsync(Signed(body));
        var duplicate = await scenario.Client.SendAsync(Signed(body));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(Paid, await StateAsync(scenario));
        Assert.Equal(["confirmed", "already_processed"], Tags(received, PaymentsMetrics.OutcomeTag));
    }

    [Fact]
    public async Task The_same_webhook_sent_10_times_at_once_has_one_effect()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var body = Body(scenario, "evt-1");
        var timestamp = Now();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => scenario.Client.SendAsync(Signed(body, timestamp)))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(Paid, await StateAsync(scenario));
        var outcomes = Tags(received, PaymentsMetrics.OutcomeTag);
        Assert.Equal(10, outcomes.Length);
        Assert.Single(outcomes, outcome => outcome is "confirmed" or "already_confirmed");
    }

    [Fact]
    public async Task A_wrong_amount_returns_200_and_does_not_confirm_the_booking()
    {
        await using var scenario = await StartAsync();

        var response = await scenario.Client.SendAsync(Signed(Body(scenario, "evt-1", amount: Deposit - 1)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new State("pending", 1, "amount_mismatch", 2, 1, 1), await StateAsync(scenario));
    }

    [Fact]
    public async Task A_late_payment_returns_200_and_is_refunded()
    {
        await using var scenario = await StartAsync();

        var response = await scenario.Client.SendAsync(Signed(Body(scenario, "evt-1", paidAt: scenario.ExpiresAt.AddSeconds(1))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new State("expired", 2, "refunded", 2, 1, 1), await StateAsync(scenario));
    }

    [Fact]
    public async Task An_unknown_txid_returns_404_and_changes_nothing()
    {
        await using var scenario = await StartAsync();

        var response = await scenario.Client.SendAsync(Signed(Body(scenario, "evt-1", txid: new string('a', 32))));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("payments.not_found.charge", await CodeAsync(response));
        Assert.Equal(Untouched, await StateAsync(scenario));
    }

    [Fact]
    public async Task Every_signature_failure_returns_the_same_401_and_changes_nothing()
    {
        await using var scenario = await StartAsync();
        var rejected = Collect(scenario, PaymentsMetrics.WebhooksRejectedName);
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var body = Body(scenario, "evt-1");
        var now = Now();
        var signature = Sign(now, body);
        var old = (long.Parse(now, CultureInfo.InvariantCulture) - 310).ToString(CultureInfo.InvariantCulture);
        var future = (long.Parse(now, CultureInfo.InvariantCulture) + 310).ToString(CultureInfo.InvariantCulture);
        var changed = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body).Replace("evt-1", "evt-2"));
        var reformatted = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body) + " ");

        (string Reason, HttpRequestMessage Request)[] cases =
        [
            ("bad_signature", Request(changed, [now], [signature])),
            ("bad_signature", Request(reformatted, [now], [signature])),
            ("bad_signature", Request(body, [now], [Sign(now, body, "another-secret-of-at-least-32-bytes-0123")])),
            ("stale_timestamp", Request(body, [old], [Sign(old, body)])),
            ("stale_timestamp", Request(body, [future], [Sign(future, body)])),
            ("missing_header", Request(body, [], [signature])),
            ("missing_header", Request(body, [now], [])),
            ("missing_header", Request(body, [], [])),
            ("malformed_header", Request(body, [now, now], [signature])),
            ("malformed_header", Request(body, [now], [signature, signature])),
            ("malformed_header", Request(body, ["soon"], [signature])),
            ("malformed_header", Request(body, [now], [signature.ToUpperInvariant()])),
            ("missing_header", Request("not json"u8.ToArray(), [], [])),
        ];

        var details = new HashSet<string>();
        foreach (var (_, request) in cases)
        {
            var response = await scenario.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Empty(response.Headers.WwwAuthenticate);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("payments.unauthorized.invalid_signature", problem.GetProperty("code").GetString());
            details.Add(problem.GetProperty("detail").GetString()!);
            Assert.Equal(Untouched, await StateAsync(scenario));
        }

        Assert.Single(details);
        Assert.Equal(cases.Select(item => item.Reason), Tags(rejected, PaymentsMetrics.ReasonTag));
        Assert.Empty(received.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Bearer_failures_keep_their_challenge()
    {
        await using var scenario = await StartAsync();

        var signIn = await scenario.Client.PostAsJsonAsync("/v1/identity/sign-in", new { email = "ana@example.com", password = "wrong-password-123" });
        var deposit = await scenario.Client.PostAsync($"/v1/payments/bookings/{Guid.NewGuid()}/deposit", null);

        foreach (var response in new[] { signIn, deposit })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        }
    }

    [Fact]
    public async Task Signed_but_invalid_bodies_return_400_and_change_nothing()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var valid = Encoding.UTF8.GetString(Body(scenario, "evt-1"));
        var amount = $"\"amountInCents\":{Deposit}";
        string[] bodies =
        [
            "",
            "not json",
            "null",
            "[]",
            "\"text\"",
            "{}",
            valid[..^1],
            valid.Replace(amount, $"\"amountInCents\":\"{Deposit}\""),
            valid.Replace(amount, "\"amountInCents\":1500.5"),
            valid.Replace(amount, "\"amountInCents\":0"),
            valid.Replace(amount, "\"amountInCents\":99999999999"),
            valid.Replace("\"evt-1\"", "7"),
            valid.Replace("\"evt-1\"", "\"with space\""),
            valid.Replace("\"evt-1\"", "\"\\ud800\""),
            valid.Replace(scenario.Txid, "not-a-txid"),
            valid.Replace("Z\"}", "\"}"),
        ];
        var requests = bodies.Select(Encoding.UTF8.GetBytes).Append([(byte)'{', (byte)'"', 0xFF, (byte)'"', (byte)'}']).ToList();

        foreach (var body in requests)
        {
            var response = await scenario.Client.SendAsync(Signed(body));

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} for {Encoding.UTF8.GetString(body)}");
            Assert.Equal("payments.validation.invalid_request", await CodeAsync(response));
        }

        Assert.Equal(Untouched, await StateAsync(scenario));
        Assert.Equal(Enumerable.Repeat("invalid_request", requests.Count), Tags(received, PaymentsMetrics.OutcomeTag));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_body_over_16_KB_returns_413_before_the_signature_and_changes_nothing(bool chunked)
    {
        var server = new ContentLengthProbe(chunked);
        await using var scenario = await StartAsync(services => services.AddSingleton<IStartupFilter>(server));
        var rejected = Collect(scenario, PaymentsMetrics.WebhooksRejectedName);
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);
        var body = Padded(Body(scenario, "evt-1"), BodyLimit + 1);

        foreach (var request in new[] { Signed(body), Request(body, [], []) })
        {
            var response = await scenario.Client.SendAsync(request);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Equal("bad_request", await CodeAsync(response));
        }

        long? expected = chunked ? null : body.Length;
        Assert.Equal([expected, expected], server.Seen);
        Assert.Equal(Untouched, await StateAsync(scenario));
        Assert.Empty(rejected.GetMeasurementSnapshot());
        Assert.Empty(received.GetMeasurementSnapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_body_of_exactly_16_KB_is_accepted(bool chunked)
    {
        var server = new ContentLengthProbe(chunked);
        await using var scenario = await StartAsync(services => services.AddSingleton<IStartupFilter>(server));
        var body = Padded(Body(scenario, "evt-1"), BodyLimit);

        var response = await scenario.Client.SendAsync(Signed(body));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Paid, await StateAsync(scenario));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Kestrel_returns_413_for_an_oversized_body(bool chunked)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var port = FreePort();
        await using var factory = ApiFactory.Create("Production", connectionString)
            .WithWebHostBuilder(builder => builder.UseSetting("urls", $"http://127.0.0.1:{port}"));
        factory.UseKestrel();
        factory.StartServer();
        using var client = new HttpClient();
        var body = new byte[BodyLimit + 1];
        var request = Request(body, [], []);
        request.RequestUri = new Uri($"http://127.0.0.1:{port}{Url}");
        request.Headers.TransferEncodingChunked = chunked;

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("bad_request", await CodeAsync(response));
    }

    [Fact]
    public async Task The_default_limit_is_300_per_minute_and_over_it_returns_429_and_changes_nothing()
    {
        await using var scenario = await StartAsync();
        var received = Collect(scenario, PaymentsMetrics.WebhooksReceivedName);

        for (var i = 0; i < 300; i++)
        {
            using var allowed = await scenario.Client.SendAsync(Request([], [], []));
            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        var response = await scenario.Client.SendAsync(Signed(Body(scenario, "evt-1")));

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("rate_limited", await CodeAsync(response));
        Assert.InRange(int.Parse(Assert.Single(response.Headers.GetValues("Retry-After")), CultureInfo.InvariantCulture), 1, 60);
        Assert.Equal(Untouched, await StateAsync(scenario));
        Assert.Empty(received.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task The_limit_is_configurable_and_separate_from_the_other_routes()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync())
            .WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:PixWebhook:PermitLimit", "1"));
        using var client = factory.CreateClient();

        var first = await client.SendAsync(Request([], [], []));
        var second = await client.SendAsync(Request([], [], []));
        var signIn = await client.PostAsJsonAsync("/v1/identity/sign-in", new { email = "ana@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, signIn.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_signed_route()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty(Url).GetProperty("post");
        var description = operation.GetProperty("description").GetString()!;
        Assert.Contains("5 minutes", description);
        Assert.Contains("16 KB", description);
        Assert.Contains("300 requests per minute", description);
        Assert.False(operation.TryGetProperty("security", out _));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404", "413", "429", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }

        var headers = operation.GetProperty("parameters").EnumerateArray().ToList();
        Assert.Equal(["X-Timestamp", "X-Signature"], headers.Select(header => header.GetProperty("name").GetString()));
        Assert.All(headers, header =>
        {
            Assert.Equal("header", header.GetProperty("in").GetString());
            Assert.True(header.GetProperty("required").GetBoolean());
        });

        var content = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json");
        string[] fields = ["eventId", "txid", "amountInCents", "paidAt"];
        Assert.Equal(fields, content.GetProperty("schema").GetProperty("properties").EnumerateObject().Select(property => property.Name));
        Assert.Equal(fields, content.GetProperty("example").EnumerateObject().Select(property => property.Name));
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
            body.GetProperty("txid").GetString()!,
            body.GetProperty("expiresAt").GetDateTimeOffset());
    }

    private static byte[] Body(Scenario scenario, string eventId, string? txid = null, int amount = Deposit, DateTimeOffset? paidAt = null)
    {
        var instant = (paidAt ?? DateTimeOffset.UtcNow).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        var offset = (paidAt ?? DateTimeOffset.UtcNow).Offset;
        var zone = offset == TimeSpan.Zero ? "Z" : (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        return JsonSerializer.SerializeToUtf8Bytes(new { eventId, txid = txid ?? scenario.Txid, amountInCents = amount, paidAt = instant + zone });
    }

    private static byte[] Padded(byte[] body, int length) =>
        [.. body, .. Enumerable.Repeat((byte)' ', length - body.Length)];

    private static string Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    private static string Sign(string timestamp, byte[] body, string secret = ApiFactory.TestWebhookSecret) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), (byte[])[.. Encoding.ASCII.GetBytes($"{timestamp}."), .. body]));

    private static HttpRequestMessage Signed(byte[] body, string? timestamp = null)
    {
        timestamp ??= Now();
        return Request(body, [timestamp], [Sign(timestamp, body)]);
    }

    private static HttpRequestMessage Request(byte[] body, string[] timestamps, string[] signatures)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (timestamps.Length > 0)
        {
            request.Headers.Add("X-Timestamp", timestamps);
        }

        if (signatures.Length > 0)
        {
            request.Headers.Add("X-Signature", signatures);
        }

        return request;
    }

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<State> StateAsync(Scenario scenario)
    {
        await using var connection = new NpgsqlConnection(scenario.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT b.status, b.version, c.status, c.version,
                   (SELECT count(*) FROM payments.webhook_events),
                   (SELECT count(processed_at) FROM payments.webhook_events)
            FROM booking.bookings b CROSS JOIN payments.charges c
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var state = new State(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt64(4), reader.GetInt64(5));
        Assert.False(await reader.ReadAsync());
        return state;
    }

    private static MetricCollector<long> Collect(Scenario scenario, string instrument) =>
        new(scenario.Factory.Services.GetRequiredService<IMeterFactory>(), PaymentsMetrics.MeterName, instrument);

    private static string[] Tags(MetricCollector<long> collector, string tag) =>
        [.. collector.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags[tag]!)];

    internal static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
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

    internal static async Task<string> TokenAsync(HttpClient client, string email, string role)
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

    internal static async Task<Guid> BookAsync(HttpClient client, string owner, string clientToken)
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

    // TestServer always sends a Content-Length, so a chunked request is simulated by removing it on the server side.
    private sealed class ContentLengthProbe(bool removeLength) : IStartupFilter
    {
        public List<long?> Seen { get; } = [];

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Path == Url)
                {
                    if (removeLength)
                    {
                        context.Request.ContentLength = null;
                    }

                    Seen.Add(context.Request.ContentLength);
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
