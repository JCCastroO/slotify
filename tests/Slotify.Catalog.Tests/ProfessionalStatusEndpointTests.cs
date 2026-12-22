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
public class ProfessionalStatusEndpointTests(PostgresFixture postgres)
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

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string action, object businessId, object professionalId, string? token) =>
        SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}/{action}", null, token);

    private static async Task<bool> GetIsActiveAsync(HttpClient client, Guid businessId, Guid professionalId, string token)
    {
        var response = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/professionals/{professionalId}", null, token);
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
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Maria");
        if (action == "reactivate")
        {
            Assert.Equal(HttpStatusCode.NoContent, (await ChangeAsync(client, "deactivate", businessId, professionalId, ana)).StatusCode);
        }

        var first = await ChangeAsync(client, action, businessId, professionalId, ana);
        var second = await ChangeAsync(client, action, businessId, professionalId, ana);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Empty(await first.Content.ReadAsStringAsync());
        Assert.Equal(action == "reactivate", await GetIsActiveAsync(client, businessId, professionalId, ana));
    }

    [Fact]
    public async Task The_add_list_and_by_id_responses_show_isActive()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var added = await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{businessId}/professionals", JsonContent.Create(new { name = "Maria" }), ana);
        var addedBody = await added.Content.ReadFromJsonAsync<JsonElement>();
        var professionalId = addedBody.GetProperty("id").GetGuid();
        Assert.True(addedBody.GetProperty("isActive").GetBoolean());
        await ChangeAsync(client, "deactivate", businessId, professionalId, ana);

        var list = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{businessId}/professionals", null, ana);

        var items = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
        Assert.False(Assert.Single(items).GetProperty("isActive").GetBoolean());
        Assert.False(await GetIsActiveAsync(client, businessId, professionalId, ana));
    }

    [Theory]
    [InlineData("deactivate", "bad-business", false)]
    [InlineData("deactivate", "bad-professional", true)]
    [InlineData("reactivate", "bad-business", false)]
    [InlineData("reactivate", "bad-professional", true)]
    public async Task A_malformed_id_returns_400_bad_request(string action, string which, bool validBusiness)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = validBusiness ? (await RegisterBusinessAsync(client, ana, "Acme")).ToString() : which;
        var professionalId = validBusiness ? which : Guid.NewGuid().ToString();

        var response = await ChangeAsync(client, action, businessId, professionalId, ana);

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
    public async Task An_unknown_or_foreign_business_and_an_unknown_or_foreign_professional_return_404(string action)
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");
        var brunosBusiness = await RegisterBusinessAsync(client, bruno, "Other");
        var anasProfessional = await AddProfessionalAsync(client, ana, anasBusiness, "Maria");

        var unknownBusiness = await ChangeAsync(client, action, Guid.NewGuid(), anasProfessional, ana);
        var foreignBusiness = await ChangeAsync(client, action, anasBusiness, anasProfessional, bruno);
        var unknownProfessional = await ChangeAsync(client, action, anasBusiness, Guid.NewGuid(), ana);
        var professionalOfAnotherBusiness = await ChangeAsync(client, action, brunosBusiness, anasProfessional, bruno);

        Assert.All([unknownBusiness, foreignBusiness, unknownProfessional, professionalOfAnotherBusiness], r => Assert.Equal(HttpStatusCode.NotFound, r.StatusCode));
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(unknownBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", (await ProblemAsync(foreignBusiness)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(unknownProfessional)).GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.professional", (await ProblemAsync(professionalOfAnotherBusiness)).GetProperty("code").GetString());
        Assert.True(await GetIsActiveAsync(client, anasBusiness, anasProfessional, ana));
    }

    [Fact]
    public async Task Reactivating_with_50_active_professionals_returns_409_professional_limit_reached()
    {
        var (factory, connectionString) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Maria");
        await ChangeAsync(client, "deactivate", businessId, professionalId, ana);
        await ExecuteAsync(
            connectionString,
            $"insert into catalog.professionals (id, business_id, name) select gen_random_uuid(), '{businessId}', 'P' || n from generate_series(1, 50) n");

        var response = await ChangeAsync(client, "reactivate", businessId, professionalId, ana);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.professional_limit_reached", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.False(await GetIsActiveAsync(client, businessId, professionalId, ana));
    }

    [Fact]
    public async Task The_status_counter_records_each_outcome_without_personal_data()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();
        var changed = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.professionals_status_changed");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var businessId = await RegisterBusinessAsync(client, ana, "Acme");
        var professionalId = await AddProfessionalAsync(client, ana, businessId, "Maria");

        await ChangeAsync(client, "deactivate", businessId, professionalId, ana);
        await ChangeAsync(client, "deactivate", businessId, professionalId, ana);
        await ChangeAsync(client, "reactivate", businessId, Guid.NewGuid(), ana);

        var measurements = changed.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["action", "outcome"], m.Tags.Keys.Order()));
        Assert.Equal(["deactivate:success", "deactivate:unchanged", "reactivate:not_found"], measurements.Select(m => $"{m.Tags["action"]}:{m.Tags["outcome"]}").Order());
    }

    [Fact]
    public async Task Swagger_lists_both_routes_with_their_statuses_and_isActive_on_every_professional_schema()
    {
        var (factory, _) = await StartAsync();
        await using var _f = factory;
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        foreach (var action in new[] { "deactivate", "reactivate" })
        {
            var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/{action}").GetProperty("post");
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
        foreach (var schema in new[] { "ProfessionalResponse", "ProfessionalDetailResponse", "AddProfessionalResponse", "EditedProfessionalResponse" })
        {
            Assert.True(schemas.GetProperty(schema).GetProperty("properties").TryGetProperty("isActive", out _), schema);
        }
    }
}
