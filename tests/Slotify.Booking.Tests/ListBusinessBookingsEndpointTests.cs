using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class ListBusinessBookingsEndpointTests(PostgresFixture postgres)
{
    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Range(Guid business, DateTimeOffset from, DateTimeOffset to, string extra = "") =>
        $"{Url(business)}?from={Iso(from)}&to={Iso(to)}{extra}";

    private static string DefaultRange(Guid business, string extra = "") =>
        Range(business, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(10), extra);

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task<Guid[]> IdsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToArray();
    }

    [Fact]
    public async Task The_owner_lists_the_business_bookings_filtered_by_range_and_professional_and_others_get_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var stranger = await TokenAsync(client, "dani@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var other = await SeedAsync(client, stranger);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        var carla = await TokenAsync(client, "carla@example.com", "client");
        var first = await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario, StartsAt("09:00")));
        var second = await CreateAsync(client, carla, Url(scenario.Business), Body(scenario, StartsAt("10:00")));
        await CreateAsync(client, bruno, Url(other.Business), Body(other, StartsAt("09:00")));
        var start = DateTimeOffset.Parse(StartsAt("09:00"), CultureInfo.InvariantCulture);

        Assert.Equal([first, second], await IdsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business), owner)));
        Assert.Equal([first, second], await IdsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business, $"&professionalId={scenario.Professional}"), owner)));
        Assert.Empty(await IdsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business, $"&professionalId={Guid.NewGuid()}"), owner)));
        Assert.Equal([first], await IdsAsync(await SendAsync(client, HttpMethod.Get, Range(scenario.Business, start, start.AddHours(1)), owner)));
        Assert.Empty(await IdsAsync(await SendAsync(client, HttpMethod.Get, Range(scenario.Business, start.AddDays(-1), start), owner)));

        var foreign = await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business), stranger);
        var unknown = await SendAsync(client, HttpMethod.Get, DefaultRange(Guid.NewGuid()), owner);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("booking.not_found.business", await CodeAsync(foreign));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business), bruno)).StatusCode);
    }

    [Fact]
    public async Task A_bad_range_or_id_returns_400_and_exactly_31_days_is_allowed()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var url = Url(scenario.Business);
        string[] invalid =
        [
            "",
            "?from=2030-05-01T00:00:00Z",
            "?from=2030-05-01&to=2030-05-10",
            "?from=2030-05-10T00:00:00Z&to=2030-05-10T00:00:00Z",
        ];

        foreach (var query in invalid)
        {
            var response = await SendAsync(client, HttpMethod.Get, url + query, owner);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("booking.validation.invalid_range", await CodeAsync(response));
        }

        var from = new DateTimeOffset(2030, 5, 1, 0, 0, 0, TimeSpan.Zero);
        var allowed = await SendAsync(client, HttpMethod.Get, Range(scenario.Business, from, from.AddDays(31)), owner);
        var tooLong = await SendAsync(client, HttpMethod.Get, Range(scenario.Business, from, from.AddDays(31).AddSeconds(1)), owner);
        var badProfessional = await SendAsync(client, HttpMethod.Get, DefaultRange(scenario.Business, "&professionalId=x"), owner);
        var badBusiness = await SendAsync(client, HttpMethod.Get, "/v1/booking/businesses/x/bookings", owner);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("booking.validation.range_too_long", await CodeAsync(tooLong));
        Assert.Equal(HttpStatusCode.BadRequest, badProfessional.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badBusiness.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_with_200_400_401_403_and_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty("/v1/booking/businesses/{businessId}/bookings").GetProperty("get");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        var names = operation.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        Assert.Contains("from", names);
        Assert.Contains("to", names);
        Assert.Contains("professionalId", names);
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
