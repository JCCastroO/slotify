using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class Step6AcceptanceTests(PostgresFixture postgres)
{
    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static string BookingUrl(Guid id) => $"/v1/booking/bookings/{id}";

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task<List<string?>> SlotStartsAsync(HttpClient client, Scenario scenario, string token)
    {
        var response = await SendAsync(client, HttpMethod.Get, $"/v1/booking/businesses/{scenario.Business}/services/{scenario.Service}/slots?date={FutureDate}", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slots").EnumerateArray()
            .Select(slot => slot.GetProperty("startsAt").GetString()).ToList();
    }

    [Fact]
    public async Task A_booked_slot_disappears_from_the_slots_endpoint()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        Assert.Contains(StartsAt("09:00"), await SlotStartsAsync(client, scenario, bruno));

        await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario, StartsAt("09:00")));

        var after = await SlotStartsAsync(client, scenario, bruno);
        Assert.DoesNotContain(StartsAt("09:00"), after);
        Assert.Contains(StartsAt("10:00"), after);
    }

    [Fact]
    public async Task A_partial_overlap_returns_409_and_an_adjacent_booking_returns_201()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        var carla = await TokenAsync(client, "carla@example.com", "client");
        await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario, StartsAt("09:00")));

        var overlapping = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), carla, Body(scenario, StartsAt("09:30")));
        var adjacent = await SendAsync(client, HttpMethod.Post, Url(scenario.Business), carla, Body(scenario, StartsAt("10:00")));

        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal("booking.conflict.slot_taken", await CodeAsync(overlapping));
        Assert.Equal(HttpStatusCode.Created, adjacent.StatusCode);
    }

    [Fact]
    public async Task A_service_price_change_does_not_change_the_existing_booking()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        var id = await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario));

        var edit = await SendAsync(
            client,
            HttpMethod.Put,
            $"/v1/catalog/businesses/{scenario.Business}/services/{scenario.Service}",
            owner,
            new { name = "Cut", durationMinutes = 30, priceInCents = 9000 });

        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var response = await SendAsync(client, HttpMethod.Get, BookingUrl(id), bruno);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var booking = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5000, booking.GetProperty("priceInCents").GetInt32());
        Assert.Equal(60, booking.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(DateTimeOffset.Parse(StartsAt()).AddHours(1), booking.GetProperty("endsAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Another_clients_booking_returns_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        var carla = await TokenAsync(client, "carla@example.com", "client");
        var id = await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario));

        var foreign = await SendAsync(client, HttpMethod.Get, BookingUrl(id), carla);
        var own = await SendAsync(client, HttpMethod.Get, BookingUrl(id), bruno);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }
}
