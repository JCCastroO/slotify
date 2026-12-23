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
public class ReadServicesEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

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

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string? token) =>
        SendAsync(client, HttpMethod.Get, url, token);

    private static async Task<Guid> RegisterBusinessAsync(HttpClient client, string token, string name)
    {
        var response = await SendAsync(client, HttpMethod.Post, BusinessesRoute, token, new { name, timeZone = "America/Sao_Paulo" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> AddServiceAsync(HttpClient client, string token, Guid businessId, string name)
    {
        var response = await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/services", token, new { name, durationMinutes = 30, priceInCents = 5000 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task List_returns_200_with_all_services_ordered_by_name_and_only_of_that_business()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var beard = await AddServiceAsync(client, ana, business, "Beard");
        var color = await AddServiceAsync(client, ana, business, "Color");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AddServiceAsync(client, ana, other, "Massage");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/services", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["items"], body.EnumerateObject().Select(p => p.Name));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([beard, color, cut], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["Beard", "Color", "Cut"], items.Select(i => i.GetProperty("name").GetString()));
        Assert.Equal(["businessId", "currency", "durationMinutes", "id", "isActive", "name", "priceInCents"], items[0].EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(30, items[0].GetProperty("durationMinutes").GetInt32());
        Assert.Equal(5000, items[0].GetProperty("priceInCents").GetInt32());
        Assert.Equal("BRL", items[0].GetProperty("currency").GetString());
    }

    [Fact]
    public async Task List_of_a_business_without_services_returns_an_empty_items_array()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/services", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task List_returns_every_service_up_to_the_create_limit_without_cutting_off()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        for (var i = 0; i < 100; i++)
        {
            await AddServiceAsync(client, ana, business, $"Service {i:000}");
        }

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/services", ana);

        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        Assert.Equal(100, items.Count);
        Assert.Equal(items.Order(StringComparer.Ordinal), items);
    }

    [Fact]
    public async Task Get_returns_200_with_the_service()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var id = await AddServiceAsync(client, ana, business, "Haircut");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/services/{id}", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["businessId", "currency", "durationMinutes", "id", "isActive", "name", "priceInCents"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(business, body.GetProperty("businessId").GetGuid());
        Assert.Equal("Haircut", body.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Get_returns_404_service_for_an_unknown_id_and_for_a_service_of_another_business()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var inOther = await AddServiceAsync(client, ana, other, "Massage");

        var unknown = await GetAsync(client, $"{BusinessesRoute}/{business}/services/{Guid.NewGuid()}", ana);
        var crossed = await GetAsync(client, $"{BusinessesRoute}/{business}/services/{inOther}", ana);

        foreach (var response in new[] { unknown, crossed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.service", (await ProblemAsync(response)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Another_owners_business_returns_404_business_on_both_routes()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var service = await AddServiceAsync(client, ana, business, "Haircut");

        var list = await GetAsync(client, $"{BusinessesRoute}/{business}/services", bruno);
        var byId = await GetAsync(client, $"{BusinessesRoute}/{business}/services/{service}", bruno);
        var unknown = await GetAsync(client, $"{BusinessesRoute}/{Guid.NewGuid()}/services", bruno);

        foreach (var response in new[] { list, byId, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.business", (await ProblemAsync(response)).GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData("not-a-guid", "")]
    [InlineData("", "/not-a-guid")]
    public async Task A_malformed_id_returns_400(string businessSegment, string serviceSegment)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var businessPart = businessSegment.Length > 0 ? businessSegment : business.ToString();

        var response = await GetAsync(client, $"{BusinessesRoute}/{businessPart}/services{serviceSegment}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_owner_role_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);
        var url = $"{BusinessesRoute}/{Guid.NewGuid()}/services";

        var anonymous = await GetAsync(client, url, null);
        var forbidden = await GetAsync(client, $"{url}/{Guid.NewGuid()}", plain);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task The_read_counters_record_outcomes_without_personal_data()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var meters = factory.Services.GetRequiredService<IMeterFactory>();
        var reads = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.service_reads");
        var lists = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.service_lists");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var service = await AddServiceAsync(client, ana, business, "Haircut");

        await GetAsync(client, $"{BusinessesRoute}/{business}/services", ana);
        await GetAsync(client, $"{BusinessesRoute}/{Guid.NewGuid()}/services", ana);
        await GetAsync(client, $"{BusinessesRoute}/{business}/services/{service}", ana);
        await GetAsync(client, $"{BusinessesRoute}/{business}/services/{Guid.NewGuid()}", ana);

        foreach (var counter in new[] { reads, lists })
        {
            var measurements = counter.GetMeasurementSnapshot();
            Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
            Assert.Equal(["found", "not_found"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
        }
    }

    [Fact]
    public async Task List_filters_by_isActive_and_returns_everything_without_it()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var first = await AddServiceAsync(client, ana, business, "Alpha");
        var second = await AddServiceAsync(client, ana, business, "Bravo");
        var third = await AddServiceAsync(client, ana, business, "Charlie");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{business}/services/{second}/deactivate", ana)).StatusCode);
        var url = $"{BusinessesRoute}/{business}/services";

        async Task<List<Guid>> IdsAsync(string query) =>
            (await (await GetAsync(client, url + query, ana)).Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        Assert.Equal([first, second, third], await IdsAsync(""));
        Assert.Equal([first, third], await IdsAsync("?isActive=true"));
        Assert.Equal([second], await IdsAsync("?isActive=false"));
        Assert.Equal([second], await IdsAsync("?isActive=False"));
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("1")]
    [InlineData("")]
    public async Task An_invalid_isActive_returns_400_problem(string value)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/services?isActive={value}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Swagger_documents_both_routes_and_every_status()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        foreach (var path in new[] { "/{businessId}/services", "/{businessId}/services/{serviceId}" })
        {
            var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}{path}").GetProperty("get");
            var responses = operation.GetProperty("responses");
            foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
            {
                Assert.True(responses.TryGetProperty(status, out _), $"{path} {status}");
            }

            Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        }

        var listParameters = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/services").GetProperty("get").GetProperty("parameters").EnumerateArray();
        Assert.Contains(listParameters, p => p.GetProperty("name").GetString() == "isActive" && p.GetProperty("in").GetString() == "query");

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("ServiceResponse", out _));
        Assert.True(schemas.TryGetProperty("ServiceListResponse", out _));
    }
}
