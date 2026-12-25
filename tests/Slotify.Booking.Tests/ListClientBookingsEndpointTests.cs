using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using static Slotify.Booking.Tests.CreateBookingEndpointTests;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class ListClientBookingsEndpointTests(PostgresFixture postgres)
{
    private const string ListUrl = "/v1/booking/bookings";

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static string Iso(DateTimeOffset value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Range(DateTimeOffset from, DateTimeOffset to) => $"{ListUrl}?from={Iso(from)}&to={Iso(to)}";

    private static string DefaultRange() => Range(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(10));

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private static async Task<JsonElement[]> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToArray();
    }

    [Fact]
    public async Task Each_client_sees_only_their_own_bookings_wrapped_in_items()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner, 0);
        var bruno = await TokenAsync(client, "bruno@example.com", "client");
        var carla = await TokenAsync(client, "carla@example.com", "client");
        var brunoBooking = await CreateAsync(client, bruno, Url(scenario.Business), Body(scenario, StartsAt("09:00")));
        var carlaBooking = await CreateAsync(client, carla, Url(scenario.Business), Body(scenario, StartsAt("10:00")));

        var brunoItems = await ItemsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(), bruno));
        var carlaItems = await ItemsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(), carla));

        var brunoItem = Assert.Single(brunoItems);
        Assert.Equal(brunoBooking, brunoItem.GetProperty("id").GetGuid());
        Assert.Equal("Cut", brunoItem.GetProperty("serviceName").GetString());
        Assert.Equal("confirmed", brunoItem.GetProperty("status").GetString());
        Assert.Equal(scenario.Business, brunoItem.GetProperty("businessId").GetGuid());
        Assert.Equal(carlaBooking, Assert.Single(carlaItems).GetProperty("id").GetGuid());

        var nobody = await TokenAsync(client, "eva@example.com", "client");
        Assert.Empty(await ItemsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(), nobody)));
    }

    [Fact]
    public async Task Bookings_are_ordered_by_start_then_id_with_ties_broken_by_id()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var firstOwner = await TokenAsync(client, "ana@example.com", "owner");
        var secondOwner = await TokenAsync(client, "dani@example.com", "owner");
        var first = await SeedAsync(client, firstOwner, 0);
        var second = await SeedAsync(client, secondOwner, 0);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        var late = await CreateAsync(client, token, Url(first.Business), Body(first, StartsAt("10:00")));
        var tieA = await CreateAsync(client, token, Url(first.Business), Body(first, StartsAt("09:00")));
        var tieB = await CreateAsync(client, token, Url(second.Business), Body(second, StartsAt("09:00")));

        var ids = (await ItemsAsync(await SendAsync(client, HttpMethod.Get, DefaultRange(), token)))
            .Select(item => item.GetProperty("id").GetGuid()).ToArray();

        Guid[] expected = [.. new[] { tieA, tieB }.Order(), late];
        Assert.Equal(expected, ids);
    }

    [Fact]
    public async Task The_range_includes_from_and_excludes_to()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", "client");
        await CreateAsync(client, token, Url(scenario.Business), Body(scenario, StartsAt("09:00")));
        var start = DateTimeOffset.Parse(StartsAt("09:00"), CultureInfo.InvariantCulture);

        var atFrom = await ItemsAsync(await SendAsync(client, HttpMethod.Get, Range(start, start.AddDays(1)), token));
        var atTo = await ItemsAsync(await SendAsync(client, HttpMethod.Get, Range(start.AddDays(-1), start), token));

        Assert.Single(atFrom);
        Assert.Empty(atTo);

        var from = Uri.EscapeDataString(start.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture));
        var to = Uri.EscapeDataString(start.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture));
        Assert.Single(await ItemsAsync(await SendAsync(client, HttpMethod.Get, $"{ListUrl}?from={from}&to={to}", token)));
    }

    private static readonly string[] InvalidQueries =
    [
        "",
        "?from=2030-05-01T00:00:00Z",
        "?to=2030-05-10T00:00:00Z",
        "?from=2030-05-01&to=2030-05-10",
        "?from=2030-05-10T00:00:00Z&to=2030-05-10T00:00:00Z",
        "?from=2030-05-10T00:00:00Z&to=2030-05-01T00:00:00Z",
    ];

    [Fact]
    public async Task A_bad_range_returns_400_and_exactly_90_days_is_allowed()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var token = await TokenAsync(client, "bruno@example.com", "client");

        foreach (var query in InvalidQueries)
        {
            var response = await SendAsync(client, HttpMethod.Get, ListUrl + query, token);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("booking.validation.invalid_range", await CodeAsync(response));
        }

        var from = new DateTimeOffset(2030, 5, 1, 0, 0, 0, TimeSpan.Zero);

        var allowed = await SendAsync(client, HttpMethod.Get, Range(from, from.AddDays(90)), token);
        var tooLong = await SendAsync(client, HttpMethod.Get, Range(from, from.AddDays(90).AddSeconds(1)), token);

        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("booking.validation.range_too_long", await CodeAsync(tooLong));
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_client_role_returns_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, DefaultRange(), null)).StatusCode);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "owner")]),
            Issuer = "slotify",
            Audience = "slotify-api",
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)), SecurityAlgorithms.HmacSha256),
        });

        var response = await SendAsync(client, HttpMethod.Get, DefaultRange(), token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_with_200_400_401_and_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");

        var operation = document.GetProperty("paths").GetProperty(ListUrl).GetProperty("get");
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        var names = operation.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()).ToArray();
        Assert.Contains("from", names);
        Assert.Contains("to", names);
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }
}
