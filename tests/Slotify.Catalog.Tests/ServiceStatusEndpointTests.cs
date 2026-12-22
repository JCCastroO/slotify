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
public class ServiceStatusEndpointTests(PostgresFixture postgres)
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

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string action, object businessId, object serviceId, string? token) =>
        SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/services/{serviceId}/{action}", null, token);

    private static async Task<bool> GetIsActiveAsync(HttpClient client, Guid businessId, Guid serviceId, string token)
    {
        var response = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/services/{serviceId}", null, token);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isActive").GetBoolean();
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

    [Theory]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    public async Task Each_action_returns_204_with_no_body_and_is_idempotent(string action)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        if (action == "reactivate")
        {
            Assert.Equal(HttpStatusCode.NoContent, (await ChangeAsync(client, "deactivate", businessId, serviceId, ana)).StatusCode);
        }

        var first = await ChangeAsync(client, action, businessId, serviceId, ana);
        var second = await ChangeAsync(client, action, businessId, serviceId, ana);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Empty(await first.Content.ReadAsStringAsync());
        Assert.Equal(action == "reactivate", await GetIsActiveAsync(client, businessId, serviceId, ana));
    }

    [Fact]
    public async Task The_list_and_by_id_reads_show_isActive_after_a_deactivation()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        await ChangeAsync(client, "deactivate", businessId, serviceId, ana);

        var list = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/services", null, ana);

        var items = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
        Assert.False(Assert.Single(items).GetProperty("isActive").GetBoolean());
        Assert.False(await GetIsActiveAsync(client, businessId, serviceId, ana));
    }

    [Fact]
    public async Task A_deactivated_service_can_be_edited_through_PUT_and_still_reports_isActive_false()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        await ChangeAsync(client, "deactivate", businessId, serviceId, ana);

        var response = await SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{businessId}/services/{serviceId}", JsonContent.Create(new { name = "Beard", durationMinutes = 45, priceInCents = 7000 }), ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isActive").GetBoolean());
    }

    [Theory]
    [InlineData("deactivate", "bad-business", false)]
    [InlineData("deactivate", "bad-service", true)]
    [InlineData("reactivate", "bad-business", false)]
    [InlineData("reactivate", "bad-service", true)]
    public async Task A_malformed_id_returns_400_bad_request(string action, string which, bool validBusiness)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = validBusiness ? (await RegisterBusinessAsync(client, ana, "Acme")).ToString() : which;
        var serviceId = validBusiness ? which : Guid.NewGuid().ToString();

        var response = await ChangeAsync(client, action, businessId, serviceId, ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    public async Task Without_a_token_returns_401(string action)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var response = await ChangeAsync(client, action, Guid.NewGuid(), Guid.NewGuid(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    public async Task A_user_without_the_owner_role_gets_403(string action)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await ChangeAsync(client, action, Guid.NewGuid(), Guid.NewGuid(), plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("reactivate")]
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_service_return_404(string action)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var anasService = await AddServiceAsync(client, ana, anasBusiness, "Haircut");

        var unknownBusiness = await ChangeAsync(client, action, Guid.NewGuid(), anasService, ana);
        var foreignBusiness = await ChangeAsync(client, action, anasBusiness, anasService, bruno);
        var unknownService = await ChangeAsync(client, action, anasBusiness, Guid.NewGuid(), ana);
        var serviceOfAnotherBusiness = await ChangeAsync(client, action, brunosBusiness, anasService, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownService, serviceOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.service", (await ProblemAsync(unknownService)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.service", (await ProblemAsync(serviceOfAnotherBusiness)).GetProperty("code").GetString());
        Assert.True(await GetIsActiveAsync(client, anasBusiness, anasService, ana));
    }

    [Fact]
    public async Task Reactivating_with_100_active_services_returns_409_service_limit_reached()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");
        await ChangeAsync(client, "deactivate", businessId, serviceId, ana);
        await ExecuteAsync(
            connectionString,
            $"insert into catalog.services (id, business_id, name, duration_minutes, price_in_cents, currency) select gen_random_uuid(), '{businessId}', 'S' || n, 30, 100, 'BRL' from generate_series(1, 100) n");

        var response = await ChangeAsync(client, "reactivate", businessId, serviceId, ana);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.service_limit_reached", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.False(await GetIsActiveAsync(client, businessId, serviceId, ana));
    }

    [Fact]
    public async Task The_status_counter_records_each_outcome_without_personal_data()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var changed = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.services_status_changed");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var serviceId = await AddServiceAsync(client, ana, businessId, "Haircut");

        await ChangeAsync(client, "deactivate", businessId, serviceId, ana);
        await ChangeAsync(client, "deactivate", businessId, serviceId, ana);
        await ChangeAsync(client, "reactivate", businessId, Guid.NewGuid(), ana);

        var measurements = changed.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["action", "outcome"], m.Tags.Keys.Order()));
        Assert.Equal(["deactivate:success", "deactivate:unchanged", "reactivate:not_found"], measurements.Select(m => $"{m.Tags["action"]}:{m.Tags["outcome"]}").Order());
    }

    [Fact]
    public async Task Swagger_lists_both_routes_with_their_statuses_and_isActive_on_every_service_schema()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        foreach (var action in new[] { "deactivate", "reactivate" })
        {
            var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/services/{{serviceId}}/{action}").GetProperty("post");
            var responses = operation.GetProperty("responses");
            var statuses = action == "reactivate"
                ? new[] { "204", "400", "401", "403", "404", "409", "500" }
                : new[] { "204", "400", "401", "403", "404", "500" };
            foreach (var status in statuses)
            {
                Assert.True(responses.TryGetProperty(status, out _), $"{action} {status}");
            }

            Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        }

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.GetProperty("ServiceResponse").GetProperty("properties").TryGetProperty("isActive", out _));
        Assert.True(schemas.GetProperty("AddServiceResponse").GetProperty("properties").TryGetProperty("isActive", out _));
    }
}
