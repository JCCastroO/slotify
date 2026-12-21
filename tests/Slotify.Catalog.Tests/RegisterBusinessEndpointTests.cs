using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Npgsql;
using System.Diagnostics.Metrics;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class RegisterBusinessEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<(WebApplicationFactory<Program> Factory, string ConnectionString)> StartAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        return (ApiFactory.Create(Environments.Development, connectionString), connectionString);
    }

    private static async Task<(string Id, string Token)> SignedInAsync(HttpClient client, string email, bool owner)
    {
        var registered = await (await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = registered.GetProperty("id").GetString()!;
        var token = await SignInAsync(client, email);
        if (owner)
        {
            using var grant = new HttpRequestMessage(HttpMethod.Put, "/v1/identity/me/roles/owner");
            grant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(grant)).StatusCode);
            token = await SignInAsync(client, email);
        }

        return (id, token);
    }

    private static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object? body, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.SendAsync(request);
    }

    private static async Task<List<(Guid Owner, string Name, string TimeZone)>> StoredAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select owner_id, name::text, time_zone from catalog.businesses order by name", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(Guid, string, string)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task An_owner_gets_201_with_the_body_and_location_and_the_business_is_stored()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (ownerId, token) = await SignedInAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, new { name = "  Barbearia Central ", timeZone = "America/Sao_Paulo" }, token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Barbearia Central", body.GetProperty("name").GetString());
        Assert.Equal("America/Sao_Paulo", body.GetProperty("timeZone").GetString());
        Assert.Equal($"/v1/catalog/businesses/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal([(Guid.Parse(ownerId), "Barbearia Central", "America/Sao_Paulo")], await StoredAsync(connectionString));
    }

    [Fact]
    public async Task A_sent_owner_id_is_ignored_and_the_business_belongs_to_the_signed_in_user()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (anaId, anaToken) = await SignedInAsync(client, "ana@example.com", owner: true);
        var (bruno, _) = await SignedInAsync(client, "bruno@example.com", owner: true);

        var response = await PostAsync(client, new Dictionary<string, string> { ["name"] = "Mine", ["timeZone"] = "UTC", ["ownerId"] = bruno, ["OwnerId"] = bruno }, anaToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal([(Guid.Parse(anaId), "Mine", "UTC")], await StoredAsync(connectionString));
    }

    [Fact]
    public async Task Invalid_fields_return_400_with_errors_keyed_name_and_time_zone()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, token) = await SignedInAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, new { name = "   ", timeZone = "E. South America Standard Time" }, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ProblemAsync(response);
        Assert.Equal("catalog.validation.business_invalid", body.GetProperty("code").GetString());
        var errors = body.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("timeZone", out _));
        Assert.Empty(await StoredAsync(connectionString));
    }

    [Fact]
    public async Task An_empty_json_object_returns_400_validation_for_both_fields()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, token) = await SignedInAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, new { }, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await ProblemAsync(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("timeZone", out _));
    }

    [Fact]
    public async Task Malformed_json_returns_400_bad_request_not_500()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, token) = await SignedInAsync(client, "ana@example.com", owner: true);
        var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = new StringContent("{not json", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await PostAsync(client, new { name = "A", timeZone = "UTC" }, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403_and_one_who_just_added_it_needs_a_new_sign_in()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, clientToken) = await SignedInAsync(client, "ana@example.com", owner: false);
        using var grant = new HttpRequestMessage(HttpMethod.Put, "/v1/identity/me/roles/owner");
        grant.Headers.Authorization = new AuthenticationHeaderValue("Bearer", clientToken);
        await client.SendAsync(grant);

        var response = await PostAsync(client, new { name = "A", timeZone = "UTC" }, clientToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await StoredAsync(connectionString));

        var renewed = await SignInAsync(client, "ana@example.com");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, new { name = "A", timeZone = "UTC" }, renewed)).StatusCode);
    }

    [Fact]
    public async Task A_duplicate_name_for_the_same_owner_returns_409_ignoring_case_but_another_owner_may_reuse_it()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, ana) = await SignedInAsync(client, "ana@example.com", owner: true);
        var (_, bruno) = await SignedInAsync(client, "bruno@example.com", owner: true);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, new { name = "Acme", timeZone = "UTC" }, ana)).StatusCode);

        var duplicate = await PostAsync(client, new { name = " ACME ", timeZone = "UTC" }, ana);
        var other = await PostAsync(client, new { name = "Acme", timeZone = "UTC" }, bruno);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("catalog.conflict.business_name_taken", (await ProblemAsync(duplicate)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.Equal(2, (await StoredAsync(connectionString)).Count);
    }

    [Theory]
    [InlineData(101, "UTC")]
    [InlineData(5000, "UTC")]
    [InlineData(10, "America/Sao_Paulo/xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public async Task Oversized_fields_return_400_and_never_reach_the_database(int nameLength, string timeZone)
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, token) = await SignedInAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, new { name = new string('a', nameLength), timeZone }, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("catalog.validation.business_invalid", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await StoredAsync(connectionString));
    }

    [Fact]
    public async Task A_huge_body_is_rejected_with_413_before_the_handler_runs()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var (_, token) = await SignedInAsync(client, "ana@example.com", owner: true);

        var response = await PostAsync(client, new { name = new string('a', 1_000_000), timeZone = "UTC" }, token);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await StoredAsync(connectionString));
    }

    [Fact]
    public async Task Failed_results_count_each_4xx_and_the_catalog_counter_records_the_same_requests()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();
        var failed = new MetricCollector<long>(meterFactory, "Slotify.Api", "slotify.api.failed_results");
        var registered = new MetricCollector<long>(meterFactory, "Slotify.Catalog", "slotify.catalog.businesses_registered");
        var (_, ana) = await SignedInAsync(client, "ana@example.com", owner: true);
        var (_, plain) = await SignedInAsync(client, "bruno@example.com", owner: false);

        await PostAsync(client, new { name = "Acme", timeZone = "UTC" }, ana);
        await PostAsync(client, new { name = "Acme", timeZone = "UTC" }, ana);
        await PostAsync(client, new { name = "", timeZone = "UTC" }, ana);
        await PostAsync(client, new { name = "X", timeZone = "UTC" }, null);
        await PostAsync(client, new { name = "X", timeZone = "UTC" }, plain);

        string Tag(CollectedMeasurement<long> m, string key) => m.Tags.Single(t => t.Key == key).Value!.ToString()!;
        var failures = failed.GetMeasurementSnapshot().Select(m => (Tag(m, "status_code"), Tag(m, "error_code"))).Order().ToList();
        Assert.Equal(
            [("400", "catalog.validation.business_invalid"), ("401", "unauthorized"), ("403", "forbidden"), ("409", "catalog.conflict.business_name_taken")],
            failures);
        Assert.Equal(["duplicate", "invalid", "success"], registered.GetMeasurementSnapshot().Select(m => Tag(m, "outcome")).Order());
    }

    [Fact]
    public async Task Swagger_lists_every_status_the_bearer_security_the_schemas_and_the_new_sign_in_note()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty(Route).GetProperty("post");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "201", "400", "401", "403", "409", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Contains("sign in again", operation.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("RegisterBusinessRequest", out var request));
        Assert.False(request.GetProperty("properties").TryGetProperty("ownerId", out _));
        Assert.True(schemas.TryGetProperty("RegisterBusinessResponse", out _));
    }
}
