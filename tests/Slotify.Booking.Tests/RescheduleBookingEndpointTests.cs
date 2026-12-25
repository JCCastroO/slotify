using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class RescheduleBookingEndpointTests(PostgresFixture postgres)
{
    private static string RescheduleUrl(Guid id) => $"/v1/booking/bookings/{id}/reschedule";

    private static string BookingUrl(Guid id) => $"/v1/booking/bookings/{id}";

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static Task MoveAsync(string connectionString, Guid id, TimeSpan fromNow) =>
        ExecuteAsync(connectionString, $"UPDATE booking.bookings SET starts_at = now() + interval '{(long)fromNow.TotalMinutes} minutes', ends_at = now() + interval '{(long)fromNow.TotalMinutes + 60} minutes' WHERE id = '{id}'");

    private static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string url, string token, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string ConnectionString, string Owner, string ClientToken, Guid Id, Scenario Scenario)> ArrangeAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create("Development", connectionString);
        var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var id = await CreateAsync(client, clientToken, Url(scenario.Business), Body(scenario));
        return (factory, client, connectionString, owner, clientToken, id, scenario);
    }

    [Fact]
    public async Task The_client_gets_200_with_the_moved_booking()
    {
        var (factory, client, _, _, clientToken, id, scenario) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(scenario.Professional, body.GetProperty("professionalId").GetGuid());
        Assert.Equal("confirmed", body.GetProperty("status").GetString());
        Assert.Equal(DateTimeOffset.Parse(StartsAt("10:00")), body.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(DateTimeOffset.Parse(StartsAt("10:00")).AddHours(1), body.GetProperty("endsAt").GetDateTimeOffset());
        var stored = await (await SendAsync(client, HttpMethod.Get, BookingUrl(id), clientToken)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(DateTimeOffset.Parse(StartsAt("10:00")), stored.GetProperty("startsAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task The_owner_gets_200_and_may_name_the_professional()
    {
        var (factory, client, _, owner, _, id, scenario) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), owner, new { startsAt = StartsAt("10:00"), professionalId = scenario.Professional });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"startsAt":"2030-01-01T10:00:00"}""")]
    [InlineData("""{"startsAt":"not-a-date"}""")]
    [InlineData("""{}""")]
    [InlineData("""{"startsAt":"2030-01-01T10:00:00-03:00","professionalId":"00000000-0000-0000-0000-000000000000"}""")]
    public async Task A_missing_offsetless_or_invalid_body_gets_400(string json)
    {
        var (factory, client, _, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PostRawAsync(client, RescheduleUrl(id), clientToken, json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_starts_at_without_an_offset_returns_the_invalid_starts_at_code()
    {
        var (factory, client, _, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = $"{FutureDate}T10:00:00" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("booking.validation.invalid_starts_at", await CodeAsync(response));
    }

    [Fact]
    public async Task A_malformed_json_body_and_a_malformed_id_get_400()
    {
        var (factory, client, _, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var badJson = await PostRawAsync(client, RescheduleUrl(id), clientToken, "{not json");
        var badId = await SendAsync(client, HttpMethod.Post, "/v1/booking/bookings/not-a-guid/reschedule", clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);
    }

    [Fact]
    public async Task An_unknown_id_another_client_and_another_owner_all_get_404()
    {
        var (factory, client, _, _, _, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        var otherClient = await TokenAsync(client, "carla@example.com", "client");
        var otherOwner = await TokenAsync(client, "dani@example.com", "owner");
        var body = new { startsAt = StartsAt("10:00") };

        var responses = new[]
        {
            await SendAsync(client, HttpMethod.Post, RescheduleUrl(Guid.NewGuid()), otherClient, body),
            await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), otherClient, body),
            await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), otherOwner, body),
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("booking.not_found.booking", await CodeAsync(response));
        }
    }

    [Fact]
    public async Task A_time_the_slots_do_not_offer_gets_422_slot_not_offered()
    {
        var (factory, client, _, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("15:00") });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.slot_not_offered", await CodeAsync(response));
    }

    [Fact]
    public async Task A_client_inside_the_two_hour_window_gets_422_change_window_closed()
    {
        var (factory, client, connectionString, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await MoveAsync(connectionString, id, TimeSpan.FromMinutes(60));

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.change_window_closed", await CodeAsync(response));
    }

    [Fact]
    public async Task A_booking_that_already_started_gets_422_booking_already_started()
    {
        var (factory, client, connectionString, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await MoveAsync(connectionString, id, TimeSpan.FromMinutes(-30));

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.booking_already_started", await CodeAsync(response));
    }

    [Fact]
    public async Task A_slot_held_by_another_booking_gets_409_slot_taken()
    {
        var (factory, client, _, _, clientToken, id, scenario) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        var other = await TokenAsync(client, "carla@example.com", "client");
        await CreateAsync(client, other, Url(scenario.Business), Body(scenario, StartsAt("10:00")));

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("booking.conflict.slot_taken", await CodeAsync(response));
    }

    [Fact]
    public async Task An_expired_booking_gets_409_booking_not_active()
    {
        var (factory, client, connectionString, _, clientToken, id, _) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await ExecuteAsync(connectionString, $"UPDATE booking.bookings SET status = 'expired' WHERE id = '{id}'");

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(id), clientToken, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("booking.conflict.booking_not_active", await CodeAsync(response));
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(Guid.NewGuid()), null, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_professional_token_gets_403()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();
        var professional = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "professional")]),
            Issuer = "slotify",
            Audience = "slotify-api",
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var response = await SendAsync(client, HttpMethod.Post, RescheduleUrl(Guid.NewGuid()), professional, new { startsAt = StartsAt("10:00") });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty("/v1/booking/bookings/{bookingId}/reschedule").GetProperty("post");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.True(operation.TryGetProperty("requestBody", out _));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409", "422" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
