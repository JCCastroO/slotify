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
public class EditProfessionalEndpointTests(PostgresFixture postgres)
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

    private static Task<Guid> AddServiceAsync(HttpClient client, string token, Guid businessId, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/services", new { name, durationMinutes = 30, priceInCents = 5000 });

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string businessId, string professionalId, HttpContent? content, string? token) =>
        SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}", content, token);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, object businessId, object professionalId, object? body, string? token) =>
        PutAsync(client, businessId.ToString()!, professionalId.ToString()!, JsonContent.Create(body), token);

    private static async Task<string> NameInDatabaseAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select name::text from catalog.professionals", connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task An_owner_gets_200_with_isActive_and_serviceIds_and_the_next_GET_shows_the_new_name()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/services/{serviceId}", null, ana)).StatusCode);

        var response = await PutAsync(client, businessId, professionalId, new { name = "  Maria " }, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["businessId", "id", "isActive", "name", "serviceIds"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(professionalId, body.GetProperty("id").GetGuid());
        Assert.Equal(businessId, body.GetProperty("businessId").GetGuid());
        Assert.Equal("Maria", body.GetProperty("name").GetString());
        Assert.True(body.GetProperty("isActive").GetBoolean());
        Assert.Equal([serviceId], body.GetProperty("serviceIds").EnumerateArray().Select(e => e.GetGuid()));

        var read = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}", null, ana);
        var readBody = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Maria", readBody.GetProperty("name").GetString());
        Assert.Equal([serviceId], readBody.GetProperty("serviceIds").EnumerateArray().Select(e => e.GetGuid()));
    }

    [Fact]
    public async Task IsActive_userId_and_unknown_properties_in_the_body_are_ignored()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");
        await ExecuteAsync(connectionString, "update catalog.professionals set is_active = false");

        var response = await PutAsync(client, businessId, professionalId, new { name = "Maria", isActive = true, userId = Guid.NewGuid(), extra = 1 }, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isActive").GetBoolean());
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select is_active from catalog.professionals", connection);
        Assert.False((bool)(await command.ExecuteScalarAsync())!);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"name":"   "}""")]
    public async Task Invalid_name_returns_400_professional_invalid_and_changes_nothing(string json)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");

        var response = await PutAsync(client, businessId.ToString(), professionalId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.professional_invalid", body.GetProperty("code").GetString());
        Assert.Equal(["name"], body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal("Joao", await NameInDatabaseAsync(connectionString));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"name":123}""")]
    public async Task Malformed_json_returns_400_bad_request(string json)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");

        var response = await PutAsync(client, businessId.ToString(), professionalId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("bad-business", false)]
    [InlineData("bad-professional", true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = validBusiness ? (await RegisterBusinessAsync(client, ana, "Acme")).ToString() : which;
        var professionalId = validBusiness ? which : Guid.NewGuid().ToString();

        var response = await PutAsync(client, businessId, professionalId, JsonContent.Create(new { name = "Maria" }), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), new { name = "Maria" }, null);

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

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), new { name = "Maria" }, plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var anasProfessional = await AddProfessionalAsync(client, ana, anasBusiness, "Joao");
        var body = new { name = "Maria" };

        var unknownBusiness = await PutAsync(client, Guid.NewGuid(), anasProfessional, body, ana);
        var foreignBusiness = await PutAsync(client, anasBusiness, anasProfessional, body, bruno);
        var unknownProfessional = await PutAsync(client, anasBusiness, Guid.NewGuid(), body, ana);
        var professionalOfAnotherBusiness = await PutAsync(client, brunosBusiness, anasProfessional, body, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
        Assert.Equal("Joao", await NameInDatabaseAsync(connectionString));
    }

    [Fact]
    public async Task The_professionals_edited_counter_records_each_outcome_without_personal_data()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var edited = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.professionals_edited");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Joao");

        await PutAsync(client, businessId, professionalId, new { name = "Maria" }, ana);
        await PutAsync(client, businessId, professionalId, new { name = "" }, ana);
        await PutAsync(client, businessId, Guid.NewGuid(), new { name = "Maria" }, ana);

        var measurements = edited.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["invalid", "not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_bearer_security_and_a_body_without_isActive_or_userId()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}").GetProperty("put");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var request = schemas.GetProperty("EditProfessionalRequest").GetProperty("properties");
        Assert.Equal(["name"], request.EnumerateObject().Select(p => p.Name));
        var response = schemas.GetProperty("EditedProfessionalResponse").GetProperty("properties");
        Assert.True(response.TryGetProperty("isActive", out _));
        Assert.True(response.TryGetProperty("serviceIds", out _));
    }
}
