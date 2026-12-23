using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class UnassignServiceEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private string connectionString = string.Empty;

    private async Task<WebApplicationFactory<Program>> StartAsync()
    {
        connectionString = await postgres.CreateDatabaseAsync();
        return ApiFactory.Create("Development", connectionString);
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

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string token, string url, object body)
    {
        var response = await SendAsync(client, HttpMethod.Post, url, token, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<Guid> RegisterBusinessAsync(HttpClient client, string token, string name) =>
        CreateAsync(client, token, BusinessesRoute, new { name, timeZone = "America/Sao_Paulo" });

    private static Task<Guid> AddProfessionalAsync(HttpClient client, string token, Guid businessId, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/professionals", new { name });

    private static Task<Guid> AddServiceAsync(HttpClient client, string token, Guid businessId, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{businessId}/services", new { name, durationMinutes = 30, priceInCents = 5000 });

    private static string LinkRoute(Guid business, Guid professional, Guid service) =>
        $"{BusinessesRoute}/{business}/professionals/{professional}/services/{service}";

    private static async Task AssignAsync(HttpClient client, string token, Guid business, Guid professional, Guid service) =>
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Put, LinkRoute(business, professional, service), token)).StatusCode);

    private static Task<HttpResponseMessage> UnassignAsync(HttpClient client, string? token, Guid business, Guid professional, Guid service) =>
        SendAsync(client, HttpMethod.Delete, LinkRoute(business, professional, service), token);

    private static async Task DeactivateAsync(HttpClient client, string token, string collection, Guid business, Guid id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{business}/{collection}/{id}/deactivate", token)).StatusCode);

    private static async Task<Guid[]> ServiceIdsAsync(HttpClient client, string token, Guid business, Guid professional)
    {
        var response = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{business}/professionals/{professional}", token);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("serviceIds").EnumerateArray().Select(e => e.GetGuid()).ToArray();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static CatalogDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        return new CatalogDbContext(builder.Options);
    }

    [Fact]
    public async Task Unassigning_returns_204_and_removes_only_that_service()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var beard = await AddServiceAsync(client, ana, business, "Beard");
        await AssignAsync(client, ana, business, professional, cut);
        await AssignAsync(client, ana, business, professional, beard);

        var response = await UnassignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([beard], await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Unassigning_a_link_that_does_not_exist_returns_204()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);

        var first = await UnassignAsync(client, ana, business, professional, cut);
        var again = await UnassignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Parallel_identical_requests_all_return_204_and_leave_no_row()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);

        var responses = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            Task.Run(() => UnassignAsync(client, ana, business, professional, cut))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        await using var context = NewContext(connectionString);
        Assert.Equal(0, await context.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM catalog.professional_services WHERE professional_id = {professional} AND service_id = {cut}")
            .SingleAsync());
    }

    [Fact]
    public async Task Two_stale_loads_removing_the_same_link_both_end_in_success_at_the_unit_of_work()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);
        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var loadedFirst = await new ProfessionalRepository(first).GetByIdAsync(professional, default);
        var loadedSecond = await new ProfessionalRepository(second).GetByIdAsync(professional, default);
        Assert.True(loadedFirst!.UnassignService(cut));
        Assert.True(loadedSecond!.UnassignService(cut));

        var winner = await ((ICatalogUnitOfWork)first).SaveChangesAsync(default);
        var loser = await ((ICatalogUnitOfWork)second).SaveChangesAsync(default);

        Assert.True(winner.IsSuccess);
        Assert.False(loser.IsSuccess);
        Assert.Same(CatalogErrors.ServiceAlreadyUnassigned, loser.Exception);
    }

    [Fact]
    public async Task Works_when_the_professional_and_the_service_are_inactive()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);
        await DeactivateAsync(client, ana, "services", business, cut);
        await DeactivateAsync(client, ana, "professionals", business, professional);

        var response = await UnassignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Unknown_or_foreign_business_returns_404_business()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var bruno = await TokenAsync(client, "bruno@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);

        var foreign = await UnassignAsync(client, bruno, business, professional, cut);
        var unknown = await UnassignAsync(client, ana, Guid.NewGuid(), professional, cut);

        foreach (var response in new[] { foreign, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.business", (await ProblemAsync(response)).GetProperty("code").GetString());
        }

        Assert.Equal([cut], await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Unknown_professional_or_one_from_another_business_returns_404_professional()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var inOther = await AddProfessionalAsync(client, ana, other, "Joana");
        var cut = await AddServiceAsync(client, ana, business, "Cut");

        var unknown = await UnassignAsync(client, ana, business, Guid.NewGuid(), cut);
        var crossed = await UnassignAsync(client, ana, business, inOther, cut);

        foreach (var response in new[] { unknown, crossed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.professional", (await ProblemAsync(response)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Unknown_service_or_one_from_another_business_returns_404_service()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var inOther = await AddServiceAsync(client, ana, other, "Cut");

        var unknown = await UnassignAsync(client, ana, business, professional, Guid.NewGuid());
        var crossed = await UnassignAsync(client, ana, business, professional, inOther);

        foreach (var response in new[] { unknown, crossed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.service", (await ProblemAsync(response)).GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_malformed_id_returns_400(int position)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var ids = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
        ids[position] = "not-a-guid";

        var response = await SendAsync(client, HttpMethod.Delete, $"{BusinessesRoute}/{ids[0]}/professionals/{ids[1]}/services/{ids[2]}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_owner_role_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var anonymous = await UnassignAsync(client, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var forbidden = await UnassignAsync(client, plain, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task The_counter_records_only_success_not_assigned_and_not_found()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var counter = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.service_unassignments");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await AssignAsync(client, ana, business, professional, cut);

        await UnassignAsync(client, ana, business, professional, cut);
        await UnassignAsync(client, ana, business, professional, cut);
        await UnassignAsync(client, ana, business, professional, Guid.NewGuid());
        await UnassignAsync(client, ana, business, Guid.NewGuid(), cut);
        await UnassignAsync(client, ana, Guid.NewGuid(), professional, cut);

        var measurements = counter.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(
            ["not_assigned", "not_found", "not_found", "not_found", "success"],
            measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_documents_the_delete_route_with_every_status()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths")
            .GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/services/{{serviceId}}")
            .GetProperty("delete");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "403", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
    }
}
