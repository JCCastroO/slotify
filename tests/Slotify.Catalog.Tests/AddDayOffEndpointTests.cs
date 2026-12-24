using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class AddDayOffEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private const string RangeJson = """{"startDate":"2027-01-04","endDate":"2027-01-08"}""";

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

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object businessId, object professionalId, string json, string? token) =>
        SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/days-off", new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static async Task<long> CountDaysOffAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from catalog.days_off", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string Token, Guid BusinessId, Guid ProfessionalId, string ConnectionString)> SeedAsync()
    {
        var (factory, connectionString) = await StartAsync();
        var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");
        return (factory, client, ana, businessId, professionalId, connectionString);
    }

    [Fact]
    public async Task An_owner_gets_201_with_the_id_and_the_dates_and_no_location_header()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PostAsync(client, businessId, professionalId, RangeJson, ana);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["id", "startDate", "endDate"], body.EnumerateObject().Select(p => p.Name));
        Assert.NotEqual(Guid.Empty, body.GetProperty("id").GetGuid());
        Assert.Equal("2027-01-04", body.GetProperty("startDate").GetString());
        Assert.Equal("2027-01-08", body.GetProperty("endDate").GetString());
        Assert.Equal(1, await CountDaysOffAsync(connectionString));
    }

    [Fact]
    public async Task Touching_ranges_are_accepted_and_an_overlapping_one_returns_409()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await PostAsync(client, businessId, professionalId, RangeJson, ana);

        var touching = await PostAsync(client, businessId, professionalId, """{"startDate":"2027-01-09","endDate":"2027-01-10"}""", ana);
        var overlapping = await PostAsync(client, businessId, professionalId, """{"startDate":"2027-01-08","endDate":"2027-01-09"}""", ana);

        Assert.Equal(HttpStatusCode.Created, touching.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal("catalog.conflict.day_off_overlap", (await ProblemAsync(overlapping)).GetProperty("code").GetString());
        Assert.Equal(2, await CountDaysOffAsync(connectionString));
    }

    [Fact]
    public async Task Two_overlapping_requests_sent_at_the_same_time_give_one_201_and_one_409()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        for (var round = 0; round < 5; round++)
        {
            var year = 2030 + round;
            var responses = await Task.WhenAll(
                Task.Run(() => PostAsync(client, businessId, professionalId, $$"""{"startDate":"{{year}}-03-01","endDate":"{{year}}-03-20"}""", ana)),
                Task.Run(() => PostAsync(client, businessId, professionalId, $$"""{"startDate":"{{year}}-03-10","endDate":"{{year}}-03-30"}""", ana)));

            Assert.Equal(
                [HttpStatusCode.Created, HttpStatusCode.Conflict],
                responses.Select(r => r.StatusCode).Order());
        }

        Assert.Equal(5, await CountDaysOffAsync(connectionString));
    }

    [Theory]
    [InlineData("""{"startDate":"2027-01-08","endDate":"2027-01-04"}""", "endDate")]
    [InlineData("""{"startDate":"2027-01-01","endDate":"2028-01-02"}""", "endDate")]
    [InlineData("""{"startDate":"2027-1-4","endDate":"2027-01-08"}""", "startDate")]
    [InlineData("""{"startDate":"2027-01-04"}""", "endDate")]
    [InlineData("""{"endDate":"2027-01-08"}""", "startDate")]
    public async Task An_invalid_range_returns_400_day_off_invalid_and_writes_nothing(string json, string key)
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PostAsync(client, businessId, professionalId, json, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.day_off_invalid", body.GetProperty("code").GetString());
        Assert.Equal([key], body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, await CountDaysOffAsync(connectionString));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"startDate":20270104,"endDate":"2027-01-08"}""")]
    public async Task A_malformed_body_returns_400_bad_request(string json)
    {
        var (factory, client, ana, businessId, professionalId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PostAsync(client, businessId, professionalId, json, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("bad-business", false)]
    [InlineData("bad-professional", true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness)
    {
        var (factory, client, ana, businessId, _, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PostAsync(client, validBusiness ? businessId.ToString() : which, validBusiness ? which : Guid.NewGuid().ToString(), RangeJson, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PostAsync(client, Guid.NewGuid(), Guid.NewGuid(), RangeJson, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await PostAsync(client, Guid.NewGuid(), Guid.NewGuid(), RangeJson, plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404_and_write_nothing()
    {
        var (factory, client, ana, anasBusiness, anasProfessional, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");

        var unknownBusiness = await PostAsync(client, Guid.NewGuid(), anasProfessional, RangeJson, ana);
        var foreignBusiness = await PostAsync(client, anasBusiness, anasProfessional, RangeJson, bruno);
        var unknownProfessional = await PostAsync(client, anasBusiness, Guid.NewGuid(), RangeJson, ana);
        var professionalOfAnotherBusiness = await PostAsync(client, brunosBusiness, anasProfessional, RangeJson, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
        Assert.Equal(0, await CountDaysOffAsync(connectionString));
    }

    [Fact]
    public async Task The_days_off_counter_records_each_outcome_with_an_outcome_tag()
    {
        var (factory, client, ana, businessId, professionalId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var meters = factory.Services.GetRequiredService<IMeterFactory>();
        var added = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.days_off_added");

        await PostAsync(client, businessId, professionalId, RangeJson, ana);
        await PostAsync(client, businessId, professionalId, RangeJson, ana);
        await PostAsync(client, businessId, professionalId, """{"startDate":"x","endDate":"y"}""", ana);
        await PostAsync(client, businessId, Guid.NewGuid(), RangeJson, ana);

        var measurements = added.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["invalid", "not_found", "overlap", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_and_the_bearer_security()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/days-off").GetProperty("post");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "201", "400", "401", "403", "404", "409", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
