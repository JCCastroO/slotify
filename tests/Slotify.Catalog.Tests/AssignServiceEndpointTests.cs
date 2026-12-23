using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class AssignServiceEndpointTests(PostgresFixture postgres)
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

    private static Task<HttpResponseMessage> AssignAsync(HttpClient client, string? token, Guid business, Guid professional, Guid service) =>
        SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{business}/professionals/{professional}/services/{service}", token);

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

    [Fact]
    public async Task Assigning_returns_204_and_the_service_shows_in_the_professional_service_ids()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var beard = await AddServiceAsync(client, ana, business, "Beard");
        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));

        var first = await AssignAsync(client, ana, business, professional, cut);
        var second = await AssignAsync(client, ana, business, professional, beard);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(new[] { cut, beard }.Order(), (await ServiceIdsAsync(client, ana, business, professional)).Order());
    }

    [Fact]
    public async Task Assigning_again_returns_204_with_no_effect()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");

        var first = await AssignAsync(client, ana, business, professional, cut);
        var again = await AssignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal([cut], await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Parallel_identical_requests_all_return_204_and_leave_one_row()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");

        var responses = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            Task.Run(() => AssignAsync(client, ana, business, professional, cut))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        await using var context = new CatalogDbContext(builder.Options);
        Assert.Equal(1, await context.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM catalog.professional_services WHERE professional_id = {professional} AND service_id = {cut}")
            .SingleAsync());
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

        var foreign = await AssignAsync(client, bruno, business, professional, cut);
        var unknown = await AssignAsync(client, ana, Guid.NewGuid(), professional, cut);

        foreach (var response in new[] { foreign, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.business", (await ProblemAsync(response)).GetProperty("code").GetString());
        }

        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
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

        var unknown = await AssignAsync(client, ana, business, Guid.NewGuid(), cut);
        var crossed = await AssignAsync(client, ana, business, inOther, cut);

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

        var unknown = await AssignAsync(client, ana, business, professional, Guid.NewGuid());
        var crossed = await AssignAsync(client, ana, business, professional, inOther);

        foreach (var response in new[] { unknown, crossed })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("catalog.not_found.service", (await ProblemAsync(response)).GetProperty("code").GetString());
        }

        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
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

        var response = await SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{ids[0]}/professionals/{ids[1]}/services/{ids[2]}", ana);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_token_returns_401_and_without_the_owner_role_403()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "ana@example.com", owner: false);

        var anonymous = await AssignAsync(client, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var forbidden = await AssignAsync(client, plain, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Assigning_an_inactive_service_returns_409_service_inactive()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await DeactivateAsync(client, ana, "services", business, cut);

        var response = await AssignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.service_inactive", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Assigning_to_an_inactive_professional_returns_409_professional_inactive()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await DeactivateAsync(client, ana, "professionals", business, professional);

        var response = await AssignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.professional_inactive", (await ProblemAsync(response)).GetProperty("code").GetString());
        Assert.Empty(await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task Both_inactive_reports_the_service_first()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        await DeactivateAsync(client, ana, "services", business, cut);
        await DeactivateAsync(client, ana, "professionals", business, professional);

        var response = await AssignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("catalog.conflict.service_inactive", (await ProblemAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Repeating_an_existing_assignment_returns_204_even_when_both_are_inactive_and_the_read_lists_the_inactive_service()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        Assert.Equal(HttpStatusCode.NoContent, (await AssignAsync(client, ana, business, professional, cut)).StatusCode);
        await DeactivateAsync(client, ana, "services", business, cut);
        await DeactivateAsync(client, ana, "professionals", business, professional);

        var again = await AssignAsync(client, ana, business, professional, cut);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal([cut], await ServiceIdsAsync(client, ana, business, professional));
    }

    [Fact]
    public async Task The_counter_records_inactive_outcomes()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var counter = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.service_assignments");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var other = await AddProfessionalAsync(client, ana, business, "Joana");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var beard = await AddServiceAsync(client, ana, business, "Beard");
        await DeactivateAsync(client, ana, "services", business, beard);
        await DeactivateAsync(client, ana, "professionals", business, other);

        await AssignAsync(client, ana, business, professional, beard);
        await AssignAsync(client, ana, business, other, cut);

        var measurements = counter.GetMeasurementSnapshot();
        Assert.Equal(["inactive", "inactive"], measurements.Select(m => (string)m.Tags["outcome"]!));
    }

    [Fact]
    public async Task The_counter_records_only_success_already_assigned_and_not_found()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var counter = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.service_assignments");
        var ana = await TokenAsync(client, "ana@example.com", owner: true);
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var professional = await AddProfessionalAsync(client, ana, business, "Maria");
        var cut = await AddServiceAsync(client, ana, business, "Cut");

        await AssignAsync(client, ana, business, professional, cut);
        await AssignAsync(client, ana, business, professional, cut);
        await AssignAsync(client, ana, business, professional, Guid.NewGuid());
        await AssignAsync(client, ana, business, Guid.NewGuid(), cut);
        await AssignAsync(client, ana, Guid.NewGuid(), professional, cut);

        var measurements = counter.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(
            ["already_assigned", "not_found", "not_found", "not_found", "success"],
            measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task Swagger_documents_the_route_with_every_status()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths")
            .GetProperty($"{BusinessesRoute}/{{businessId}}/professionals/{{professionalId}}/services/{{serviceId}}")
            .GetProperty("put");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "204", "400", "401", "403", "404", "409", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        Assert.True(document.GetProperty("components").GetProperty("schemas").TryGetProperty("ProfessionalDetailResponse", out _));
    }
}
