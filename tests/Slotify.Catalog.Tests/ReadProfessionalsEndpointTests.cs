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
public class ReadProfessionalsEndpointTests(PostgresFixture postgres)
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

    private static async Task<Guid> AddProfessionalAsync(HttpClient client, string token, Guid businessId, string name)
    {
        var response = await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/professionals", token, new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task List_returns_200_with_all_professionals_ordered_by_name_and_only_of_that_business()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var beard = await AddProfessionalAsync(client, ana, business, "Beard");
        var color = await AddProfessionalAsync(client, ana, business, "Color");
        var cut = await AddProfessionalAsync(client, ana, business, "Cut");
        await AddProfessionalAsync(client, ana, other, "Ana Souza");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["items"], body.EnumerateObject().Select(p => p.Name));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([beard, color, cut], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["Beard", "Color", "Cut"], items.Select(i => i.GetProperty("name").GetString()));
        Assert.Equal(["businessId", "id", "isActive", "name"], items[0].EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task List_of_a_business_without_professionals_returns_an_empty_items_array()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task List_returns_every_professional_up_to_the_create_limit_without_cutting_off()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        for (var i = 0; i < 50; i++)
        {
            await AddProfessionalAsync(client, ana, business, $"Professional {i:000}");
        }

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals", ana);

        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        Assert.Equal(50, items.Count);
        Assert.Equal(items.Order(StringComparer.Ordinal), items);
    }

    [Fact]
    public async Task Get_returns_200_with_the_professional()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var id = await AddProfessionalAsync(client, ana, business, "Maria Lima");

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{id}", ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["businessId", "id", "isActive", "name", "serviceIds"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal(business, body.GetProperty("businessId").GetGuid());
        Assert.Equal("Maria Lima", body.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Get_returns_404_professional_for_an_unknown_id_and_for_a_professional_of_another_business()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var inOther = await AddProfessionalAsync(client, ana, other, "Ana Souza");

        var unknown = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{Guid.NewGuid()}", ana);
        var crossed = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{inOther}", ana);

        foreach (var response in new[] { unknown, crossed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.professional", (await ProblemAsync(response)).GetProperty("code").GetString());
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
        var professional = await AddProfessionalAsync(client, ana, business, "Maria Lima");

        var list = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals", bruno);
        var byId = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{professional}", bruno);
        var unknown = await GetAsync(client, $"{BusinessesRoute}/{Guid.NewGuid()}/professionals", bruno);

        foreach (var response in new[] { list, byId, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.business", (await ProblemAsync(response)).GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData("not-a-guid", "")]
    [InlineData("", "/not-a-guid")]
    public async Task A_malformed_id_returns_400(string businessSegment, string professionalSegment)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var businessPart = businessSegment.Length > 0 ? businessSegment : business.ToString();

        var response = await GetAsync(client, $"{BusinessesRoute}/{businessPart}/professionals{professionalSegment}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_owner_role_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);
        var url = $"{BusinessesRoute}/{Guid.NewGuid()}/professionals";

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
        var reads = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.professional_reads");
        var lists = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.professional_lists");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria Lima");

        await GetAsync(client, $"{BusinessesRoute}/{business}/professionals", ana);
        await GetAsync(client, $"{BusinessesRoute}/{Guid.NewGuid()}/professionals", ana);
        await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{professional}", ana);
        await GetAsync(client, $"{BusinessesRoute}/{business}/professionals/{Guid.NewGuid()}", ana);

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
        var first = await AddProfessionalAsync(client, ana, business, "Alpha");
        var second = await AddProfessionalAsync(client, ana, business, "Bravo");
        var third = await AddProfessionalAsync(client, ana, business, "Charlie");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{business}/professionals/{second}/deactivate", ana)).StatusCode);
        var url = $"{BusinessesRoute}/{business}/professionals";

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

        var response = await GetAsync(client, $"{BusinessesRoute}/{business}/professionals?isActive={value}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Swagger_documents_both_routes_and_every_status()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        foreach (var path in new[] { "/{businessId}/professionals", "/{businessId}/professionals/{professionalId}" })
        {
            var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}{path}").GetProperty("get");
            var responses = operation.GetProperty("responses");
            foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
            {
                Assert.True(responses.TryGetProperty(status, out _), $"{path} {status}");
            }

            Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        }

        var listParameters = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals").GetProperty("get").GetProperty("parameters").EnumerateArray();
        Assert.Contains(listParameters, p => p.GetProperty("name").GetString() == "isActive" && p.GetProperty("in").GetString() == "query");

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("ProfessionalResponse", out _));
        Assert.True(schemas.TryGetProperty("ProfessionalDetailResponse", out _));
        Assert.True(schemas.TryGetProperty("ProfessionalListResponse", out _));
    }
}
