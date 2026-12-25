using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class SlotsEndpointTests(PostgresFixture postgres)
{
    private const string Password = "Tr0ub4dor&3-horse";

    private static readonly string[] Days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    private static string FutureDate => DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd");

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    private static async Task<string> TokenAsync(HttpClient client, string email, string? role)
    {
        await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password });
        var token = await SignInAsync(client, email);
        if (role is not null)
        {
            var grant = await SendAsync(client, HttpMethod.Put, $"/v1/identity/me/roles/{role}", token);
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
            token = await SignInAsync(client, email);
        }

        return token;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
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

    private static async Task<Guid> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed record Scenario(Guid Business, Guid Service, Guid Professional);

    private static async Task<Scenario> SeedAsync(HttpClient client, string owner)
    {
        var business = await CreateAsync(client, owner, "/v1/catalog/businesses", new { name = "Acme", timeZone = "America/Sao_Paulo" });
        var root = $"/v1/catalog/businesses/{business}";
        var service = await CreateAsync(client, owner, $"{root}/services", new { name = "Cut", durationMinutes = 60, priceInCents = 5000 });
        var professional = await CreateAsync(client, owner, $"{root}/professionals", new { name = "Maria" });
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/services/{service}", owner)).StatusCode);
        var hours = new { days = Days.Select(day => new { day, intervals = new[] { new { start = "09:00", end = "11:00" } } }) };
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, $"{root}/professionals/{professional}/working-hours", owner, hours)).StatusCode);
        return new Scenario(business, service, professional);
    }

    private static string Url(Guid business, Guid service, string query) =>
        $"/v1/booking/businesses/{business}/services/{service}/slots{query}";

    [Fact]
    public async Task Returns_200_with_offset_bearing_times_in_the_business_time_zone()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var date = FutureDate;

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, scenario.Service, $"?date={date}"), owner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["date", "slots", "timeZone"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(date, body.GetProperty("date").GetString());
        Assert.Equal("America/Sao_Paulo", body.GetProperty("timeZone").GetString());
        var slots = body.GetProperty("slots").EnumerateArray().ToList();
        Assert.Equal(5, slots.Count);
        Assert.Equal($"{date}T09:00:00-03:00", slots[0].GetProperty("startsAt").GetString());
        Assert.Equal($"{date}T10:00:00-03:00", slots[0].GetProperty("endsAt").GetString());
        Assert.Equal($"{date}T10:00:00-03:00", slots[^1].GetProperty("startsAt").GetString());
        Assert.All(slots, slot => Assert.Equal(scenario.Professional, slot.GetProperty("professionalId").GetGuid()));
    }

    [Fact]
    public async Task Filters_by_professional_id()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, scenario.Service, $"?date={FutureDate}&professionalId={scenario.Professional}"), owner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slots").GetArrayLength());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?date=2027-02-30")]
    [InlineData("?date=15-01-2027")]
    [InlineData("?date=tomorrow")]
    public async Task An_invalid_or_missing_date_returns_400_problem(string query)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, scenario.Service, query), owner);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("booking.validation.invalid_date", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_service_returns_404_service()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, Guid.NewGuid(), $"?date={FutureDate}"), owner);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("booking.not_found.service", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_professional_returns_404_professional()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, scenario.Service, $"?date={FutureDate}&professionalId={Guid.NewGuid()}"), owner);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("booking.not_found.professional", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Get, Url(Guid.NewGuid(), Guid.NewGuid(), $"?date={FutureDate}"), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("professional")]
    [InlineData("owner")]
    public async Task A_client_a_professional_and_an_owner_can_all_list_slots(string? role)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var owner = await TokenAsync(client, "ana@example.com", "owner");
        var scenario = await SeedAsync(client, owner);
        var token = await TokenAsync(client, "bruno@example.com", role);

        var response = await SendAsync(client, HttpMethod.Get, Url(scenario.Business, scenario.Service, $"?date={FutureDate}"), token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_documents_the_route_with_an_example_and_the_error_codes()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths")
            .GetProperty("/v1/booking/businesses/{businessId}/services/{serviceId}/slots").GetProperty("get");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        Assert.Equal(
            ["date", "professionalId"],
            operation.GetProperty("parameters").EnumerateArray()
                .Where(p => p.GetProperty("in").GetString() == "query")
                .Select(p => p.GetProperty("name").GetString()!).Order());
        var example = responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("example");
        Assert.Equal("America/Sao_Paulo", example.GetProperty("timeZone").GetString());
        Assert.Contains("booking.validation.invalid_date", operation.GetProperty("description").GetString());
    }
}
