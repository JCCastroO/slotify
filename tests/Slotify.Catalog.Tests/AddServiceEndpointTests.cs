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
public class AddServiceEndpointTests(PostgresFixture postgres)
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

    private static async Task<Guid> RegisterBusinessAsync(HttpClient client, string token, string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BusinessesRoute) { Content = JsonContent.Create(new { name, timeZone = "America/Sao_Paulo" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string businessId, HttpContent? content, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BusinessesRoute}/{businessId}/services") { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object businessId, object? body, string? token) =>
        PostAsync(client, businessId.ToString()!, JsonContent.Create(body), token);

    private static object Valid(string name = "Haircut") => new { name, durationMinutes = 30, priceInCents = 5000 };

    private static async Task<List<(Guid BusinessId, string Name, int Duration, int Price, string Currency)>> StoredAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select business_id, name::text, duration_minutes, price_in_cents, currency from catalog.services order by name", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(Guid, string, int, int, string)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetString(4)));
        }

        return rows;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task An_owner_gets_201_with_the_body_and_location_and_the_service_is_stored()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");

        var response = await PostAsync(client, businessId, new { name = "  Haircut ", durationMinutes = 30, priceInCents = 5000 }, ana);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal(["businessId", "currency", "durationMinutes", "id", "isActive", "name", "priceInCents"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(businessId, body.GetProperty("businessId").GetGuid());
        Assert.Equal("Haircut", body.GetProperty("name").GetString());
        Assert.Equal(30, body.GetProperty("durationMinutes").GetInt32());
        Assert.Equal(5000, body.GetProperty("priceInCents").GetInt32());
        Assert.Equal("BRL", body.GetProperty("currency").GetString());
        Assert.True(body.GetProperty("isActive").GetBoolean());
        Assert.Equal($"/v1/catalog/businesses/{businessId}/services/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal([(businessId, "Haircut", 30, 5000, "BRL")], await StoredAsync(connectionString));
    }

    [Fact]
    public async Task A_sent_owner_id_is_ignored_and_another_owners_business_stays_404()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var brunoId = Guid.NewGuid().ToString();

        var foreign = await PostAsync(client, anasBusiness, new { name = "Haircut", durationMinutes = 30, priceInCents = 5000, ownerId = brunoId }, bruno);
        var own = await PostAsync(client, brunosBusiness, new { name = "Haircut", durationMinutes = 30, priceInCents = 5000, ownerId = Guid.NewGuid() }, bruno);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreign)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        Assert.Equal([(brunosBusiness, "Haircut", 30, 5000, "BRL")], await StoredAsync(connectionString));
    }

    [Fact]
    public async Task An_unknown_business_returns_404()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, Guid.NewGuid(), Valid(), ana);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("{}", new[] { "name", "durationMinutes", "priceInCents" })]
    [InlineData("""{"name":"  ","durationMinutes":7,"priceInCents":-1}""", new[] { "name", "durationMinutes", "priceInCents" })]
    [InlineData("""{"name":"A","durationMinutes":30,"priceInCents":10000001}""", new[] { "priceInCents" })]
    [InlineData("""{"name":"A","durationMinutes":481,"priceInCents":10}""", new[] { "durationMinutes" })]
    public async Task Invalid_fields_return_400_service_invalid_with_field_errors(string json, string[] fields)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");

        var response = await PostAsync(client, businessId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.service_invalid", body.GetProperty("code").GetString());
        Assert.Equal(fields.Order(), body.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order());
        Assert.Empty(await StoredAsync(connectionString));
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

        var response = await PostAsync(client, businessId.ToString(), new StringContent(json, Encoding.UTF8, "application/json"), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_malformed_business_id_returns_400_bad_request()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, "not-a-guid", Valid(), ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PostAsync(client, Guid.NewGuid(), Valid(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await PostAsync(client, Guid.NewGuid(), Valid(), plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await StoredAsync(connectionString));
    }

    [Fact]
    public async Task A_duplicate_name_returns_409_ignoring_case_but_another_business_may_reuse_it()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var first = await RegisterBusinessAsync(client, ana, "First");
        var second = await RegisterBusinessAsync(client, ana, "Second");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, first, Valid("Haircut"), ana)).StatusCode);

        var duplicate = await PostAsync(client, first, Valid(" HAIRCUT "), ana);
        var other = await PostAsync(client, second, Valid("Haircut"), ana);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("catalog.conflict.service_name_taken", (await ProblemAsync(duplicate)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(2, (await StoredAsync(connectionString)).Count);
    }

    [Fact]
    public async Task The_101st_service_returns_409_service_limit_reached()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var seed = new NpgsqlCommand(
                "insert into catalog.services (id, business_id, name, duration_minutes, price_in_cents, currency) select gen_random_uuid(), @b, 'S' || n, 30, 100, 'BRL' from generate_series(1, 100) n",
                connection);
            seed.Parameters.AddWithValue("b", businessId);
            await seed.ExecuteNonQueryAsync();
        }

        var response = await PostAsync(client, businessId, Valid("One more"), ana);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.service_limit_reached", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Equal(100, (await StoredAsync(connectionString)).Count);
    }

    [Fact]
    public async Task The_services_added_counter_records_each_outcome_without_personal_data()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var added = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.services_added");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");

        await PostAsync(client, businessId, Valid(), ana);
        await PostAsync(client, businessId, Valid(), ana);
        await PostAsync(client, businessId, new { name = "", durationMinutes = 30, priceInCents = 1 }, ana);
        await PostAsync(client, Guid.NewGuid(), Valid(), ana);

        var measurements = added.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["duplicate", "invalid", "not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_bearer_security_and_the_schemas()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/services").GetProperty("post");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "201", "400", "401", "403", "404", "409", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("AddServiceRequest", out var request));
        Assert.False(request.GetProperty("properties").TryGetProperty("ownerId", out _));
        Assert.True(schemas.TryGetProperty("AddServiceResponse", out _));
    }
}
