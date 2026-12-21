using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class GetBusinessEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync(string environment = "Development") =>
        ApiFactory.Create(environment, await postgres.CreateDatabaseAsync());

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
        using var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(new { name, timeZone = "America/Sao_Paulo" }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string id, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{Route}/{id}");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client.SendAsync(request);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task The_owner_gets_200_with_id_name_and_time_zone()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var id = await RegisterBusinessAsync(client, ana, "Barbearia Central");

        var response = await GetAsync(client, id.ToString(), ana);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["id", "name", "timeZone"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(id, body.GetProperty("id").GetGuid());
        Assert.Equal("Barbearia Central", body.GetProperty("name").GetString());
        Assert.Equal("America/Sao_Paulo", body.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task Another_owners_business_and_an_unknown_id_return_the_same_404()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var anasBusiness = await RegisterBusinessAsync(client, ana, "Acme");

        var foreign = await GetAsync(client, anasBusiness.ToString(), bruno);
        var unknown = await GetAsync(client, Guid.NewGuid().ToString(), bruno);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var foreignBody = await ProblemAsync(foreign);
        var unknownBody = await ProblemAsync(unknown);
        Assert.Equal("catalog.not_found.business", foreignBody.GetProperty("code").GetString());
        Assert.Equal("catalog.not_found.business", unknownBody.GetProperty("code").GetString());
        foreach (var name in new[] { "type", "title", "status", "detail", "code" })
        {
            Assert.Equal(foreignBody.GetProperty(name).ToString(), unknownBody.GetProperty(name).ToString());
        }

        Assert.Equal(
            foreignBody.EnumerateObject().Select(p => p.Name).Order(),
            unknownBody.EnumerateObject().Select(p => p.Name).Order());
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task A_malformed_id_returns_400_bad_request_problem_details(string environment)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        string ana;
        await using (var seed = ApiFactory.Create("Development", connectionString))
        {
            using var seedClient = seed.CreateClient();
            ana = await TokenAsync(seedClient, "ana@example.com", owner: true);
        }

        await using var factory = ApiFactory.Create(environment, connectionString);
        using var client = factory.CreateClient();

        var response = await GetAsync(client, "not-a-guid", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await GetAsync(client, Guid.NewGuid().ToString(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_user_without_the_owner_role_gets_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var response = await GetAsync(client, Guid.NewGuid().ToString(), plain);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_read_counter_records_found_and_not_found_without_personal_data()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var reads = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.business_reads");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var id = await RegisterBusinessAsync(client, ana, "Acme");

        await GetAsync(client, id.ToString(), ana);
        await GetAsync(client, Guid.NewGuid().ToString(), ana);

        var measurements = reads.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["found", "not_found"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_documents_the_route_and_every_status()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{Route}/{{id}}").GetProperty("get");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
