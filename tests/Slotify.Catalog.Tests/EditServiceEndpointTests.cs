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
public class EditServiceEndpointTests(PostgresFixture postgres)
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

    private static async Task<Guid> RegisterBusinessAsync(HttpClient client, string token, string name)
    {
        var response = await SendAsync(client, HttpMethod.Post, BusinessesRoute, JsonContent.Create(new { name, timeZone = "America/Sao_Paulo" }), token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> AddServiceAsync(HttpClient client, string token, Guid businessId, string name)
    {
        var response = await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/services", JsonContent.Create(new { name, durationMinutes = 30, priceInCents = 5000 }), token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string businessId, string serviceId, HttpContent? content, string? token) =>
        SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{businessId}/services/{serviceId}", content, token);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, object businessId, object serviceId, object? body, string? token) =>
        PutAsync(client, businessId.ToString()!, serviceId.ToString()!, JsonContent.Create(body), token);

    private static object Valid(string name = "Beard") => new { name, durationMinutes = 45, priceInCents = 7000 };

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
    public async Task An_owner_gets_200_with_the_by_id_representation_and_the_next_GET_shows_it()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");

        var response = await PutAsync(client, businessId, serviceId, new { name = "  Beard ", durationMinutes = 45, priceInCents = 7000 }, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["businessId", "currency", "durationMinutes", "id", "isActive", "name", "priceInCents"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(serviceId, body.GetProperty("id").GetGuid());
        Assert.Equal(businessId, body.GetProperty("businessId").GetGuid());
        Assert.Equal("Beard", body.GetProperty("name").GetString());
        Assert.Equal(45, body.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(7000, body.GetProperty("priceInCents").GetInt32());
        Assert.Equal("BRL", body.GetProperty("currency").GetString());
        Assert.True(body.GetProperty("isActive").GetBoolean());

        var read = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/services/{serviceId}", null, ana);
        Assert.Equal(body.ToString(), (await read.Content.ReadFromJsonAsync<JsonElement>()).ToString());
    }

    [Fact]
    public async Task IsActive_and_unknown_properties_in_the_body_are_ignored()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        await ExecuteAsync(connectionString, "update catalog.services set is_active = false");

        var response = await PutAsync(client, businessId, serviceId, new { name = "Beard", durationMinutes = 45, priceInCents = 7000, isActive = true, ownerId = Guid.NewGuid(), extra = 1 }, ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isActive").GetBoolean());
    }

    [Theory]
    [InlineData("{}", new[] { "name", "durationMinutes", "priceInCents" })]
    [InlineData("""{"name":"  ","durationMinutes":7,"priceInCents":-1}""", new[] { "name", "durationMinutes", "priceInCents" })]
    [InlineData("""{"name":"A","durationMinutes":30,"priceInCents":10000001}""", new[] { "priceInCents" })]
    public async Task Invalid_fields_return_400_service_invalid_and_change_nothing(string json, string[] fields)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");

        var response = await PutAsync(client, businessId.ToString(), serviceId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.service_invalid", body.GetProperty("code").GetString());
        Assert.Equal(fields.Order(), body.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order());
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select name::text from catalog.services", connection);
        Assert.Equal("Haircut", await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"name":"A","durationMinutes":"abc","priceInCents":10}""")]
    public async Task Malformed_json_returns_400_bad_request(string json)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");

        var response = await PutAsync(client, businessId.ToString(), serviceId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_empty_body_without_content_type_returns_a_4xx_problem()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");

        var response = await PutAsync(client, businessId.ToString(), serviceId.ToString(), null, ana);

        Assert.InRange((int)response.StatusCode, 400, 499);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("bad-business", false)]
    [InlineData("bad-service", true)]
    public async Task A_malformed_id_returns_400_bad_request(string which, bool validBusiness)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = validBusiness ? (await RegisterBusinessAsync(client, ana, "Acme")).ToString() : which;
        var serviceId = validBusiness ? which : Guid.NewGuid().ToString();

        var response = await PutAsync(client, businessId, serviceId, JsonContent.Create(Valid()), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), Valid(), null);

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

        var response = await PutAsync(client, Guid.NewGuid(), Guid.NewGuid(), Valid(), plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_service_return_404()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var anasService = await AddServiceAsync(client, ana, anasBusiness, "Haircut");

        var unknownBusiness = await PutAsync(client, Guid.NewGuid(), anasService, Valid(), ana);
        var foreignBusiness = await PutAsync(client, anasBusiness, anasService, Valid(), bruno);
        var unknownService = await PutAsync(client, anasBusiness, Guid.NewGuid(), Valid(), ana);
        var serviceOfAnotherBusiness = await PutAsync(client, brunosBusiness, anasService, Valid(), bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownService, serviceOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.service", (await ProblemAsync(unknownService)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.service", (await ProblemAsync(serviceOfAnotherBusiness)).GetProperty("code").GetString());
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select name::text from catalog.services", connection);
        Assert.Equal("Haircut", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task A_name_taken_by_an_active_service_returns_409_without_existingServiceId()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        await AddServiceAsync(client, ana, businessId, "Beard");
        var haircut = await AddServiceAsync(client, ana, businessId, "Haircut");

        var response = await PutAsync(client, businessId, haircut, Valid(" BEARD "), ana);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.conflict.service_name_taken", body.GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("existingServiceId", out _));
    }

    [Fact]
    public async Task A_name_taken_by_an_inactive_service_returns_409_with_existingServiceId_on_PUT_and_POST()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var beard = await AddServiceAsync(client, ana, businessId, "Beard");
        var haircut = await AddServiceAsync(client, ana, businessId, "Haircut");
        await ExecuteAsync(connectionString, $"update catalog.services set is_active = false where id = '{beard}'");

        var put = await PutAsync(client, businessId, haircut, Valid("beard"), ana);
        var post = await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/services", JsonContent.Create(Valid("BEARD")), ana);

        foreach (var response in new[] { put, post })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await ProblemAsync(response);
            Assert.Equal("catalog.conflict.service_name_taken", body.GetProperty("code").GetString());
            Assert.Equal(beard, body.GetProperty("existingServiceId").GetGuid());
        }
    }

    [Fact]
    public async Task The_services_edited_counter_records_each_outcome_without_personal_data()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var edited = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.services_edited");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        await AddServiceAsync(client, ana, businessId, "Beard");
        var haircut = await AddServiceAsync(client, ana, businessId, "Haircut");

        await PutAsync(client, businessId, haircut, Valid("Color"), ana);
        await PutAsync(client, businessId, haircut, Valid("Beard"), ana);
        await PutAsync(client, businessId, haircut, new { name = "", durationMinutes = 30, priceInCents = 1 }, ana);
        await PutAsync(client, businessId, Guid.NewGuid(), Valid(), ana);

        var measurements = edited.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["duplicate", "invalid", "not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_bearer_security_and_the_extension_member()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/services/{{serviceId}}").GetProperty("put");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        Assert.Contains("existingServiceId", operation.GetProperty("description").GetString());
        var postOperation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/services").GetProperty("post");
        Assert.Contains("existingServiceId", postOperation.GetProperty("description").GetString());
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("EditServiceRequest", out var request));
        Assert.False(request.GetProperty("properties").TryGetProperty("isActive", out _));
        Assert.True(schemas.GetProperty("ServiceResponse").GetProperty("properties").TryGetProperty("isActive", out _));
    }
}
