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
public class SetWorkingHoursEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private const string WeekJson = """
        {"days":[
          {"day":"sunday","intervals":[{"start":"10:00","end":"14:00"}]},
          {"day":"monday","intervals":[{"start":"13:00","end":"18:00"},{"start":"09:00","end":"12:00"}]}
        ]}
        """;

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

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, object businessId, object professionalId, string json, string? token) =>
        SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/working-hours", new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static async Task<long> CountIntervalsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from catalog.working_intervals", connection);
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
    public async Task An_owner_gets_200_with_the_saved_week_ordered_by_day_and_start()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PutAsync(client, businessId, professionalId, WeekJson, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["days"], body.EnumerateObject().Select(p => p.Name));
        var days = body.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(["monday", "sunday"], days.Select(d => d.GetProperty("day").GetString()));
        var monday = days[0].GetProperty("intervals").EnumerateArray().ToList();
        Assert.Equal(["09:00", "13:00"], monday.Select(i => i.GetProperty("start").GetString()));
        Assert.Equal(["12:00", "18:00"], monday.Select(i => i.GetProperty("end").GetString()));
        Assert.Equal(["start", "end"], monday[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(3, await CountIntervalsAsync(connectionString));
    }

    [Fact]
    public async Task A_second_put_replaces_the_week_and_an_empty_list_clears_it()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await PutAsync(client, businessId, professionalId, WeekJson, ana);

        var replaced = await PutAsync(client, businessId, professionalId, """{"days":[{"day":"friday","intervals":[{"start":"08:00","end":"09:00"}]}]}""", ana);
        Assert.Equal(1, await CountIntervalsAsync(connectionString));
        var cleared = await PutAsync(client, businessId, professionalId, """{"days":[]}""", ana);

        Assert.Equal("friday", (await replaced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("days")[0].GetProperty("day").GetString());
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(0, (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("days").GetArrayLength());
        Assert.Equal(0, await CountIntervalsAsync(connectionString));
    }

    [Theory]
    [InlineData("""{"days":[{"day":"monday","intervals":[{"start":"09:00","end":"09:03"}]}]}""", "days[0].intervals[0]")]
    [InlineData("""{"days":[{"day":"monday","intervals":[{"start":"9am","end":"10:00"}]}]}""", "days[0].intervals[0]")]
    [InlineData("""{"days":[{"day":"someday","intervals":[]}]}""", "days[0].day")]
    [InlineData("""{"days":[{"day":"monday","intervals":[]},{"day":"monday","intervals":[]}]}""", "days[1].day")]
    public async Task An_invalid_interval_returns_400_invalid_interval_and_changes_nothing(string json, string key)
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await PutAsync(client, businessId, professionalId, WeekJson, ana);

        var response = await PutAsync(client, businessId, professionalId, json, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.invalid_interval", body.GetProperty("code").GetString());
        Assert.Equal([key], body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal(3, await CountIntervalsAsync(connectionString));
    }

    [Fact]
    public async Task Overlapping_intervals_return_400_intervals_overlap_and_change_nothing()
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PutAsync(client, businessId, professionalId, """{"days":[{"day":"tuesday","intervals":[{"start":"09:00","end":"12:00"},{"start":"11:00","end":"13:00"}]}]}""", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.intervals_overlap", body.GetProperty("code").GetString());
        Assert.Equal(["days[0].intervals[1]"], body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal(0, await CountIntervalsAsync(connectionString));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{}")]
    [InlineData("""{"days":"monday"}""")]
    public async Task A_malformed_body_or_a_missing_days_list_returns_400_bad_request(string json)
    {
        var (factory, client, ana, businessId, professionalId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await PutAsync(client, businessId, professionalId, WeekJson, ana);

        var response = await PutAsync(client, businessId, professionalId, json, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Equal(3, await CountIntervalsAsync(connectionString));
    }

    [Theory]
    [InlineData("bad-business", false)]
    [InlineData("bad-professional", true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness)
    {
        var (factory, client, ana, businessId, _, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await PutAsync(client, validBusiness ? businessId.ToString() : which, validBusiness ? which : Guid.NewGuid().ToString(), WeekJson, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), WeekJson, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), WeekJson, plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404_and_write_nothing()
    {
        var (factory, client, ana, anasBusiness, anasProfessional, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");

        var unknownBusiness = await PutAsync(client, Guid.NewGuid(), anasProfessional, WeekJson, ana);
        var foreignBusiness = await PutAsync(client, anasBusiness, anasProfessional, WeekJson, bruno);
        var unknownProfessional = await PutAsync(client, anasBusiness, Guid.NewGuid(), WeekJson, ana);
        var professionalOfAnotherBusiness = await PutAsync(client, brunosBusiness, anasProfessional, WeekJson, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
        Assert.Equal(0, await CountIntervalsAsync(connectionString));
    }

    [Fact]
    public async Task The_working_hours_counter_and_the_api_failure_counter_record_each_outcome()
    {
        var (factory, client, ana, businessId, professionalId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var meters = factory.Services.GetRequiredService<IMeterFactory>();
        var sets = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.working_hours_set");
        var failures = new MetricCollector<long>(meters, "Slotify.Api", "slotify.api.failed_results");

        await PutAsync(client, businessId, professionalId, WeekJson, ana);
        await PutAsync(client, businessId, professionalId, """{"days":[{"day":"monday","intervals":[{"start":"09:00","end":"09:03"}]}]}""", ana);
        await PutAsync(client, businessId, Guid.NewGuid(), WeekJson, ana);

        var measurements = sets.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["invalid", "not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
        Assert.Equal(2, failures.GetMeasurementSnapshot().Count);
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_bearer_security_and_examples_in_the_spec_shape()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/working-hours").GetProperty("put");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        var requestExample = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("example");
        Assert.Equal("monday", requestExample.GetProperty("days")[0].GetProperty("day").GetString());
        Assert.Equal("09:00", requestExample.GetProperty("days")[0].GetProperty("intervals")[0].GetProperty("start").GetString());
        var responseExample = responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("example");
        Assert.Equal(JsonValueKind.Array, responseExample.GetProperty("days").ValueKind);
    }
}
