using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class GetWorkingHoursEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private const string WeekJson = """
        {"days":[
          {"day":"monday","intervals":[{"start":"09:00","end":"12:00"},{"start":"13:00","end":"18:00"}]},
          {"day":"sunday","intervals":[{"start":"10:00","end":"14:00"}]}
        ]}
        """;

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

    private static string Route(object businessId, object professionalId) =>
        $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/working-hours";

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid businessId, Guid professionalId, string json, string token) =>
        SendAsync(client, HttpMethod.Put, Route(businessId, professionalId), new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, object businessId, object professionalId, string? token) =>
        SendAsync(client, HttpMethod.Get, Route(businessId, professionalId), null, token);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string Token, Guid BusinessId, Guid ProfessionalId)> SeedAsync()
    {
        var factory = ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());
        var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await CreateAsync(client, ana, BusinessesRoute, new { name = "Acme", timeZone = "America/Sao_Paulo" });
        var professionalId = await CreateAsync(client, ana, $"{BusinessesRoute}/{businessId}/professionals", new { name = "Joao" });
        return (factory, client, ana, businessId, professionalId);
    }

    [Fact]
    public async Task The_week_saved_by_put_round_trips_identical_through_get()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var put = await PutAsync(client, businessId, professionalId, WeekJson, ana);

        var response = await GetAsync(client, businessId, professionalId, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(await put.Content.ReadAsStringAsync(), body);
        Assert.Equal(
            JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(WeekJson)),
            JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(body)));
    }

    [Fact]
    public async Task An_empty_week_returns_an_empty_days_list()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await GetAsync(client, businessId, professionalId, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["days"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, body.GetProperty("days").GetArrayLength());
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_professional_return_404()
    {
        var (factory, client, ana, anasBusiness, anasProfessional) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await CreateAsync(client, bruno, BusinessesRoute, new { name = "Other", timeZone = "America/Sao_Paulo" });
        await PutAsync(client, anasBusiness, anasProfessional, WeekJson, ana);

        var unknownBusiness = await GetAsync(client, Guid.NewGuid(), anasProfessional, ana);
        var foreignBusiness = await GetAsync(client, anasBusiness, anasProfessional, bruno);
        var unknownProfessional = await GetAsync(client, anasBusiness, Guid.NewGuid(), ana);
        var professionalOfAnotherBusiness = await GetAsync(client, brunosBusiness, anasProfessional, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_malformed_id_returns_400_bad_request()
    {
        var (factory, client, ana, businessId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await GetAsync(client, businessId, "nope", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_owner_role_403()
    {
        var (factory, client, _, _, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var plain = await TokenAsync(client, "plain@example.com", owner: false);

        var anonymous = await GetAsync(client, Guid.NewGuid(), Guid.NewGuid(), null);
        var forbidden = await GetAsync(client, Guid.NewGuid(), Guid.NewGuid(), plain);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task The_read_counter_records_found_and_not_found_with_an_outcome_tag()
    {
        var (factory, client, ana, businessId, professionalId) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var reads = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.working_hours_reads");

        await GetAsync(client, businessId, professionalId, ana);
        await GetAsync(client, businessId, Guid.NewGuid(), ana);

        var measurements = reads.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["found", "not_found"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_documents_the_get_operation()
    {
        var (factory, client, _, _, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/working-hours").GetProperty("get");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
