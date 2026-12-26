using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class DepositEndpointTests(PostgresFixture postgres)
{
    private const string Password = "Tr0ub4dor&3-horse";

    private static readonly string[] Days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    private sealed record Started(WebApplicationFactory<Program> Factory, string ConnectionString);

    private async Task<Started> StartAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        return new Started(ApiFactory.Create("Development", connectionString), connectionString);
    }

    private static string DepositUrl(Guid bookingId) => $"/v1/payments/bookings/{bookingId}/deposit";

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

    private static async Task<JsonElement> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<Guid> BookAsync(HttpClient client, string owner, string clientToken, int priceInCents)
    {
        var business = (await CreateAsync(client, owner, "/v1/catalog/businesses", new { name = "Acme", timeZone = "America/Sao_Paulo" })).GetProperty("id").GetGuid();
        var root = $"/v1/catalog/businesses/{business}";
        var service = (await CreateAsync(client, owner, $"{root}/services", new { name = "Cut", durationMinutes = 60, priceInCents })).GetProperty("id").GetGuid();
        var professional = (await CreateAsync(client, owner, $"{root}/professionals", new { name = "Maria" })).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/services/{service}", owner)).StatusCode);
        var hours = new { days = Days.Select(day => new { day, intervals = new[] { new { start = "09:00", end = "11:00" } } }) };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/working-hours", owner, hours)).StatusCode);
        var startsAt = $"{DateTime.UtcNow.AddDays(3):yyyy-MM-dd}T09:00:00-03:00";
        var booking = await CreateAsync(client, clientToken, $"/v1/booking/businesses/{business}/bookings", new { serviceId = service, professionalId = professional, startsAt });
        return booking.GetProperty("id").GetGuid();
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task<long> ChargeCountAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM payments.charges", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Returns_200_with_the_deposit_and_a_repeat_returns_the_same_values()
    {
        var (factory, connectionString) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken, 5001);

        var first = await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken);
        var repeat = await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        var body = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Matches("^[0-9a-f]{32}$", body.GetProperty("txid").GetString());
        Assert.Equal(1501, body.GetProperty("amountInCents").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("pixCode").GetString()));
        var expiresAt = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.True(expiresAt > DateTimeOffset.UtcNow.AddMinutes(14) && expiresAt <= DateTimeOffset.UtcNow.AddMinutes(15));
        Assert.Equal(TimeSpan.Zero, expiresAt.Offset);
        Assert.Equal(body.ToString(), (await repeat.Content.ReadFromJsonAsync<JsonElement>()).ToString());
        Assert.Equal(1, await ChargeCountAsync(connectionString));
    }

    [Fact]
    public async Task Concurrent_requests_create_one_charge_and_all_return_the_same_txid()
    {
        var (factory, connectionString) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken, 5000);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var txids = await Task.WhenAll(responses.Select(async response => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("txid").GetString()));
        Assert.Single(txids.Distinct());
        Assert.Equal(1, await ChargeCountAsync(connectionString));
    }

    [Fact]
    public async Task A_confirmed_booking_returns_409_booking_not_active()
    {
        var (factory, connectionString) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken, 0);

        var response = await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("payments.conflict.booking_not_active", await CodeAsync(response));
        Assert.Equal(0, await ChargeCountAsync(connectionString));
    }

    [Fact]
    public async Task A_cancelled_booking_returns_409_even_after_a_charge_was_issued()
    {
        var (factory, _) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken, 5000);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"/v1/booking/bookings/{bookingId}/cancel", clientToken)).StatusCode);

        var response = await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), clientToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("payments.conflict.booking_not_active", await CodeAsync(response));
    }

    [Fact]
    public async Task Another_clients_booking_and_an_unknown_booking_return_the_same_404()
    {
        var (factory, connectionString) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var other = await TokenAsync(client, "carla@example.com", "client");
        var bookingId = await BookAsync(client, owner, clientToken, 5000);

        var responses = new[]
        {
            await SendAsync(client, HttpMethod.Post, DepositUrl(bookingId), other),
            await SendAsync(client, HttpMethod.Post, DepositUrl(Guid.NewGuid()), clientToken),
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("payments.not_found.booking", await CodeAsync(response));
        }

        Assert.Equal(0, await ChargeCountAsync(connectionString));
    }

    [Fact]
    public async Task A_malformed_id_returns_400_invalid_request()
    {
        var (factory, _) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, "/v1/payments/bookings/not-a-guid/deposit", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("payments.validation.invalid_request", await CodeAsync(response));
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_client_role_403()
    {
        var (factory, _) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();
        var owner = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "owner")]),
            Issuer = "slotify",
            Audience = "slotify-api",
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var anonymous = await SendAsync(client, HttpMethod.Post, DepositUrl(Guid.NewGuid()), null);
        var wrongRole = await SendAsync(client, HttpMethod.Post, DepositUrl(Guid.NewGuid()), owner);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_with_its_responses()
    {
        var (factory, _) = await StartAsync();
        await using var host = factory;
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty("/v1/payments/bookings/{bookingId}/deposit").GetProperty("post");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
