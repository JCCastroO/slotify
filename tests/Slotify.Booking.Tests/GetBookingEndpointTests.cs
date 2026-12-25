using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class GetBookingEndpointTests(PostgresFixture postgres)
{
    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static string BookingUrl(Guid id) => $"/v1/booking/bookings/{id}";

    private static async Task<Guid> BookAsync(HttpClient client, string clientToken, Scenario scenario) =>
        await CreateAsync(client, clientToken, Url(scenario.Business), Body(scenario));

    [Fact]
    public async Task The_client_gets_200_with_the_booking()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var id = await BookAsync(client, clientToken, scenario);

        var response = await SendAsync(client, HttpMethod.Get, BookingUrl(id), clientToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(scenario.Business, body.GetProperty("businessId").GetGuid());
        Assert.Equal(scenario.Service, body.GetProperty("serviceId").GetGuid());
        Assert.Equal(scenario.Professional, body.GetProperty("professionalId").GetGuid());
        Assert.Equal("confirmed", body.GetProperty("status").GetString());
        Assert.Equal("Cut", body.GetProperty("serviceName").GetString());
        Assert.Equal(DateTimeOffset.Parse(StartsAt()), body.GetProperty("startsAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task The_owner_of_the_business_gets_200()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var id = await BookAsync(client, clientToken, scenario);

        var response = await SendAsync(client, HttpMethod.Get, BookingUrl(id), owner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Another_client_another_owner_and_an_unknown_id_all_get_the_same_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var clientToken = await TokenAsync(client, "bruno@example.com", "client");
        var otherClient = await TokenAsync(client, "carla@example.com", "client");
        var otherOwner = await TokenAsync(client, "dani@example.com", "owner");
        var id = await BookAsync(client, clientToken, scenario);

        var responses = new[]
        {
            await SendAsync(client, HttpMethod.Get, BookingUrl(id), otherClient),
            await SendAsync(client, HttpMethod.Get, BookingUrl(id), otherOwner),
            await SendAsync(client, HttpMethod.Get, BookingUrl(Guid.NewGuid()), clientToken),
        };

        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("booking.not_found.booking", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Get, BookingUrl(Guid.NewGuid()), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_malformed_id_returns_400()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var token = await TokenAsync(client, "bruno@example.com", "client");

        var response = await SendAsync(client, HttpMethod.Get, "/v1/booking/bookings/not-a-guid", token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_with_200_400_401_and_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty("/v1/booking/bookings/{bookingId}").GetProperty("get");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
