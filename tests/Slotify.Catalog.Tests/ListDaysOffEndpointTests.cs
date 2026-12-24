using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class ListDaysOffEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<(WebApplicationFactory<Program> Factory, string ConnectionString)> StartAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        return (ApiFactory.Create("Development", connectionString), connectionString);
    }

    private static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    private static async Task<string> TokenAsync(HttpClient client, string email, bool owner)
    {
        await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password });
        var token = await SignInAsync(client, email);
        if (owner)
        {
            using var grant = new HttpRequestMessage(HttpMethod.Put, "/v1/identity/me/roles/owner");
            grant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(grant)).StatusCode);
            token = await SignInAsync(client, email);
        }

        return token;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, HttpContent? content, string? token)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.SendAsync(request);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, JsonContent.Create(body), token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<Guid> RegisterBusinessAsync(HttpClient client, string token, string name) =>
        CreateAsync(client, token, BusinessesRoute, new { name, timeZone = "America/Sao_Paulo" });

    private static Task<Guid> AddProfessionalAsync(HttpClient client, string token, Guid businessId, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/professionals", new { name });

    private static Task<Guid> AddDayOffAsync(HttpClient client, string token, Guid businessId, Guid professionalId, string start, string end) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/days-off", new { startDate = start, endDate = end });

    private static Task<HttpResponseMessage> ListAsync(HttpClient client, object businessId, object professionalId, string query, string? token) =>
        SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/days-off{query}", null, token);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string Token, Guid BusinessId, Guid ProfessionalId)> SeedAsync()
    {
        var (factory, _) = await StartAsync();
        var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");
        return (factory, client, ana, businessId, professionalId);
    }

    [Fact]
    public async Task Ranges_touching_either_edge_are_included_and_ranges_just_outside_are_excluded()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-01", "2027-01-09");
        var touchingFrom = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-10", "2027-01-10");
        var inside = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-15", "2027-01-16");
        var touchingTo = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-20", "2027-01-25");
        await AddDayOffAsync(client, ana, businessId, professionalId, "2027-02-01", "2027-02-02");

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-10&to=2027-01-20", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["items"], body.EnumerateObject().Select(p => p.Name));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([touchingFrom, inside, touchingTo], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["id", "startDate", "endDate"], items[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal("2027-01-10", items[0].GetProperty("startDate").GetString());
        Assert.Equal("2027-01-10", items[0].GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task A_day_off_that_spans_the_whole_range_is_included()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var spanning = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-01", "2027-03-01");

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-10&to=2027-01-20", ana);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(spanning, Assert.Single(body.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Items_are_ordered_by_start_date_regardless_of_insertion_order()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var third = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-03-01", "2027-03-02");
        var first = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-01", "2027-01-02");
        var second = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-02-01", "2027-02-02");

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-01&to=2027-12-31", ana);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([first, second, third], body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task A_range_without_matches_returns_an_empty_items_array()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-01&to=2027-01-31", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Days_off_of_another_professional_are_excluded()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var otherProfessional = await AddProfessionalAsync(client, ana, businessId, "Maria");
        var mine = await AddDayOffAsync(client, ana, businessId, professionalId, "2027-01-04", "2027-01-08");
        await AddDayOffAsync(client, ana, businessId, otherProfessional, "2027-01-05", "2027-01-06");

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-01&to=2027-01-31", ana);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(mine, Assert.Single(body.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("", "from,to")]
    [InlineData("?from=2027-01-01", "to")]
    [InlineData("?to=2027-01-01", "from")]
    [InlineData("?from=2027-1-1&to=2027-01-31", "from")]
    [InlineData("?from=2027-01-01&to=abc", "to")]
    [InlineData("?from=2027-01-31&to=2027-01-01", "to")]
    [InlineData("?from=2027-01-01&to=2028-01-02", "to")]
    public async Task A_missing_invalid_or_oversized_range_returns_400_with_the_field_keys(string query, string keys)
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await ListAsync(client, businessId, professionalId, query, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.day_off_range_invalid", body.GetProperty("code").GetString());
        Assert.Equal(keys.Split(','), body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task A_range_of_366_days_is_accepted()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await ListAsync(client, businessId, professionalId, "?from=2027-01-01&to=2028-01-01", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("bad-business", false)]
    [InlineData("bad-professional", true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness)
    {
        var (factory, client, ana, businessId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await ListAsync(client, validBusiness ? businessId.ToString() : which, validBusiness ? which : Guid.NewGuid().ToString(), "?from=2027-01-01&to=2027-01-31", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await ListAsync(client, Guid.NewGuid(), Guid.NewGuid(), "?from=2027-01-01&to=2027-01-31", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await ListAsync(client, Guid.NewGuid(), Guid.NewGuid(), "?from=2027-01-01&to=2027-01-31", plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404()
    {
        var (factory, client, ana, anasBusiness, anasProfessional) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        const string query = "?from=2027-01-01&to=2027-01-31";

        var unknownBusiness = await ListAsync(client, Guid.NewGuid(), anasProfessional, query, ana);
        var foreignBusiness = await ListAsync(client, anasBusiness, anasProfessional, query, bruno);
        var unknownProfessional = await ListAsync(client, anasBusiness, Guid.NewGuid(), query, ana);
        var professionalOfAnotherBusiness = await ListAsync(client, brunosBusiness, anasProfessional, query, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_days_off_list_counter_records_each_outcome_with_an_outcome_tag()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var meters = factory.Services.GetRequiredService<IMeterFactory>();
        var lists = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.days_off_lists");

        await ListAsync(client, businessId, professionalId, "?from=2027-01-01&to=2027-01-31", ana);
        await ListAsync(client, businessId, professionalId, "", ana);
        await ListAsync(client, businessId, Guid.NewGuid(), "?from=2027-01-01&to=2027-01-31", ana);

        var measurements = lists.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["invalid", "not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_query_parameters_and_the_bearer_security()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/days-off").GetProperty("get");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        var parameters = operation.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Contains("from", parameters);
        Assert.Contains("to", parameters);
        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
