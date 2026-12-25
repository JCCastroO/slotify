using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class CancelBookingEndpointTests(PostgresFixture postgres)
{
    private static string CancelUrl(Guid id) => $"/v1/booking/bookings/{id}/cancel";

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

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string ConnectionString, string Owner, string ClientToken, Guid Id)> ArrangeAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create("Development", connectionString);
        var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var id = await CreateAsync(client, clientToken, Url(scenario.Business), Body(scenario));
        return (factory, client, connectionString, owner, clientToken, id);
    }

    [Fact]
    public async Task The_client_gets_204_and_the_booking_becomes_cancelled()
    {
        var (factory, client, _, _, clientToken, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var booking = await (await SendAsync(client, HttpMethod.Get, BookingUrl(id), clientToken)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", booking.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Repeating_the_cancel_returns_204_again()
    {
        var (factory, client, _, _, clientToken, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;

        var first = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);
        var second = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
    }

    [Fact]
    public async Task The_owner_of_the_business_gets_204_even_inside_the_change_window()
    {
        var (factory, client, connectionString, owner, _, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await MoveAsync(connectionString, id, TimeSpan.FromMinutes(30));

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), owner);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_id_another_client_and_another_owner_all_get_404()
    {
        var (factory, client, _, _, _, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        var otherClient = await TokenAsync(client, "carla@example.com", "client");
        var otherOwner = await TokenAsync(client, "dani@example.com", "owner");

        var responses = new[]
        {
            await SendAsync(client, HttpMethod.Post, CancelUrl(Guid.NewGuid()), otherClient),
            await SendAsync(client, HttpMethod.Post, CancelUrl(id), otherClient),
            await SendAsync(client, HttpMethod.Post, CancelUrl(id), otherOwner),
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("booking.not_found.booking", await CodeAsync(response));
        }
    }

    [Fact]
    public async Task A_client_inside_the_two_hour_window_gets_422_change_window_closed()
    {
        var (factory, client, connectionString, _, clientToken, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await MoveAsync(connectionString, id, TimeSpan.FromMinutes(60));

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.change_window_closed", await CodeAsync(response));
    }

    [Fact]
    public async Task A_booking_that_already_started_gets_422_booking_already_started()
    {
        var (factory, client, connectionString, _, clientToken, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await MoveAsync(connectionString, id, TimeSpan.FromMinutes(-30));

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("booking.business.booking_already_started", await CodeAsync(response));
    }

    [Fact]
    public async Task An_expired_booking_gets_409_booking_not_active()
    {
        var (factory, client, connectionString, _, clientToken, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        await ExecuteAsync(connectionString, $"UPDATE booking.bookings SET status = 'expired' WHERE id = '{id}'");

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("booking.conflict.booking_not_active", await CodeAsync(response));
    }

    [Fact]
    public async Task A_professional_token_gets_403()
    {
        var (factory, client, _, _, _, id) = await ArrangeAsync();
        await using var _f = factory;
        using var _c = client;
        var professional = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "professional")]),
            Issuer = "slotify",
            Audience = "slotify-api",
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(id), professional);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Post, CancelUrl(Guid.NewGuid()), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_malformed_id_returns_400()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Post, "/v1/booking/bookings/not-a-guid/cancel", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route()
    {
        await using var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty("/v1/booking/bookings/{bookingId}/cancel").GetProperty("post");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "403", "404", "409", "422" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
