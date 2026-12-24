using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class RemoveDayOffEndpointTests(PostgresFixture postgres)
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

    private static Task<Guid> AddDayOffAsync(HttpClient client, string token, Guid businessId, Guid professionalId, string start = "2027-01-04", string end = "2027-01-08") =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/days-off", new { startDate = start, endDate = end });

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, object businessId, object professionalId, object dayOffId, string? token) =>
        SendAsync(client, HttpMethod.Delete, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/days-off/{dayOffId}", null, token);

    private static async Task<long> CountDaysOffAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from catalog.days_off", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> ProblemCodeAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
    }

    private async Task<(WebApplicationFactory<Program> Factory, HttpClient Client, string Token, Guid BusinessId, Guid ProfessionalId, Guid DayOffId, string ConnectionString)> SeedAsync()
    {
        var (factory, connectionString) = await StartAsync();
        var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");
        var dayOffId = await AddDayOffAsync(client, ana, businessId, professionalId);
        return (factory, client, ana, businessId, professionalId, dayOffId, connectionString);
    }

    [Fact]
    public async Task An_owner_gets_204_with_no_body_and_only_that_day_off_is_deleted()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await AddDayOffAsync(client, ana, businessId, professionalId, "2027-02-01", "2027-02-02");

        var response = await DeleteAsync(client, businessId, professionalId, dayOffId, ana);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, await CountDaysOffAsync(connectionString));
    }

    [Fact]
    public async Task A_deleted_range_can_be_added_again()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        await DeleteAsync(client, businessId, professionalId, dayOffId, ana);

        await AddDayOffAsync(client, ana, businessId, professionalId);
    }

    [Fact]
    public async Task A_repeated_delete_or_an_unknown_day_off_returns_404_day_off()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        await DeleteAsync(client, businessId, professionalId, dayOffId, ana);

        var repeated = await DeleteAsync(client, businessId, professionalId, dayOffId, ana);
        var unknown = await DeleteAsync(client, businessId, professionalId, Guid.NewGuid(), ana);

        Assert.Equal(HttpStatusCode.NotFound, repeated.StatusCode);
        Assert.Equal("catalog.not_found.day_off", await ProblemCodeAsync(repeated));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("catalog.not_found.day_off", await ProblemCodeAsync(unknown));
    }

    [Fact]
    public async Task A_day_off_of_another_professional_or_business_returns_404_and_is_kept()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var otherProfessional = await AddProfessionalAsync(client, ana, businessId, "Bia");
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var brunosProfessional = await AddProfessionalAsync(client, bruno, brunosBusiness, "Caio");

        var anotherProfessional = await DeleteAsync(client, businessId, otherProfessional, dayOffId, ana);
        var anotherBusiness = await DeleteAsync(client, brunosBusiness, brunosProfessional, dayOffId, bruno);

        Assert.Equal(HttpStatusCode.NotFound, anotherProfessional.StatusCode);
        Assert.Equal("catalog.not_found.day_off", await ProblemCodeAsync(anotherProfessional));
        Assert.Equal(HttpStatusCode.NotFound, anotherBusiness.StatusCode);
        Assert.Equal("catalog.not_found.day_off", await ProblemCodeAsync(anotherBusiness));
        Assert.Equal(1, await CountDaysOffAsync(connectionString));
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, connectionString) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");

        var unknownBusiness = await DeleteAsync(client, Guid.NewGuid(), professionalId, dayOffId, ana);
        var foreignBusiness = await DeleteAsync(client, businessId, professionalId, dayOffId, bruno);
        var unknownProfessional = await DeleteAsync(client, businessId, Guid.NewGuid(), dayOffId, ana);
        var professionalOfAnotherBusiness = await DeleteAsync(client, brunosBusiness, professionalId, dayOffId, bruno);

        Assert.Equal("catalog.not_found.business", await ProblemCodeAsync(unknownBusiness));
        Assert.Equal("catalog.not_found.business", await ProblemCodeAsync(foreignBusiness));
        Assert.Equal("catalog.not_found.professional", await ProblemCodeAsync(unknownProfessional));
        Assert.Equal("catalog.not_found.professional", await ProblemCodeAsync(professionalOfAnotherBusiness));
        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal(1, await CountDaysOffAsync(connectionString));
    }

    [Theory]
    [InlineData("bad-business", false, false)]
    [InlineData("bad-professional", true, false)]
    [InlineData("bad-day-off", true, true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness, bool validProfessional)
    {
        var (factory, client, ana, businessId, professionalId, _, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;

        var response = await DeleteAsync(
            client,
            validBusiness ? businessId : which,
            validProfessional ? professionalId : validBusiness ? which : Guid.NewGuid(),
            validProfessional ? which : Guid.NewGuid(),
            ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await DeleteAsync(client, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await DeleteAsync(client, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task The_removals_counter_records_success_and_not_found_with_an_outcome_tag()
    {
        var (factory, client, ana, businessId, professionalId, dayOffId, _) = await SeedAsync();
        await using var _f = factory;
        using var _c = client;
        var meters = factory.Services.GetRequiredService<IMeterFactory>();
        var removals = new MetricCollector<long>(meters, "Slotify.Catalog", "slotify.catalog.days_off_removals");

        await DeleteAsync(client, businessId, professionalId, dayOffId, ana);
        await DeleteAsync(client, businessId, professionalId, dayOffId, ana);

        var measurements = removals.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_and_the_bearer_security()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/days-off/{{dayOffId}}").GetProperty("delete");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
