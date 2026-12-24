using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class OfferedServicesEndpointTests(PostgresFixture postgres)
{
    private const string BusinessesRoute = "/v1/catalog/businesses";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync() =>
        ApiFactory.Create("Development", await postgres.CreateDatabaseAsync());

    private static async Task<string> SignInAsync(HttpClient client, string email) =>
        (await (await client.PostAsJsonAsync("/v1/identity/sign-in", new { email, password = Password }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    private static async Task<string> TokenAsync(HttpClient client, string email, string? role = null)
    {
        await client.PostAsJsonAsync("/v1/identity/register", new { email, password = Password });
        var token = await SignInAsync(client, email);
        if (role is not null)
        {
            using var grant = new HttpRequestMessage(HttpMethod.Put, $"/v1/identity/me/roles/{role}");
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

    private static Task<Guid> AddServiceAsync(HttpClient client, string token, Guid business, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{business}/services", new { name, durationMinutes = 30, priceInCents = 5000 });

    private static Task<Guid> AddProfessionalAsync(HttpClient client, string token, Guid business, string name) =>
        CreateAsync(client, token, $"{BusinessesRoute}/{business}/professionals", new { name });

    private static async Task AssignAsync(HttpClient client, string token, Guid business, Guid professional, Guid service) =>
        Assert.True((await SendAsync(client, HttpMethod.Put, $"{BusinessesRoute}/{business}/professionals/{professional}/services/{service}", token)).IsSuccessStatusCode);

    private static async Task DeactivateAsync(HttpClient client, string token, string collection, Guid business, Guid id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(client, HttpMethod.Post, $"{BusinessesRoute}/{business}/{collection}/{id}/deactivate", token)).StatusCode);

    private static Task<HttpResponseMessage> OfferedAsync(HttpClient client, object business, string? token) =>
        SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{business}/offered-services", token);

    [Fact]
    public async Task A_client_a_professional_and_a_foreign_owner_all_get_200_with_the_active_services_and_professionals()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var beard = await AddServiceAsync(client, ana, business, "Beard");
        var joao = await AddProfessionalAsync(client, ana, business, "Joao");
        var bia = await AddProfessionalAsync(client, ana, business, "Bia");
        await AssignAsync(client, ana, business, joao, cut);
        await AssignAsync(client, ana, business, bia, cut);
        await AssignAsync(client, ana, business, joao, beard);
        var tokens = new[]
        {
            await TokenAsync(client, "client@example.com"),
            await TokenAsync(client, "pro@example.com", "professional"),
            await TokenAsync(client, "other-owner@example.com", "owner"),
        };

        foreach (var token in tokens)
        {
            var response = await OfferedAsync(client, business, token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(["businessId", "services"], body.EnumerateObject().Select(p => p.Name));
            Assert.Equal(business, body.GetProperty("businessId").GetGuid());
            var services = body.GetProperty("services").EnumerateArray().ToList();
            Assert.Equal([beard, cut], services.Select(s => s.GetProperty("id").GetGuid()));
            Assert.Equal(["id", "name", "durationMinutes", "priceInCents", "currency", "professionals"], services[0].EnumerateObject().Select(p => p.Name));
            Assert.Equal(30, services[0].GetProperty("durationMinutes").GetInt32());
            Assert.Equal(5000, services[0].GetProperty("priceInCents").GetInt32());
            Assert.Equal("BRL", services[0].GetProperty("currency").GetString());
            Assert.Equal([joao], services[0].GetProperty("professionals").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
            Assert.Equal([bia, joao], services[1].GetProperty("professionals").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        }
    }

    [Fact]
    public async Task Professionals_expose_only_id_and_name_and_no_owner_only_field_leaks()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var joao = await AddProfessionalAsync(client, ana, business, "Joao");
        await AssignAsync(client, ana, business, joao, cut);
        var plain = await TokenAsync(client, "client@example.com");

        var raw = await (await OfferedAsync(client, business, plain)).Content.ReadAsStringAsync();

        var professional = JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("services")[0].GetProperty("professionals")[0];
        Assert.Equal(["id", "name"], professional.EnumerateObject().Select(p => p.Name));
        foreach (var forbidden in new[] { "isActive", "ownerId", "serviceIds", "createdAt" })
        {
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Inactive_services_and_inactive_professionals_never_appear_and_a_service_without_professionals_is_still_listed()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var other = await RegisterBusinessAsync(client, ana, "Other");
        var cut = await AddServiceAsync(client, ana, business, "Cut");
        var hidden = await AddServiceAsync(client, ana, business, "Hidden");
        var lonely = await AddServiceAsync(client, ana, business, "Lonely");
        await AddServiceAsync(client, ana, other, "Massage");
        var joao = await AddProfessionalAsync(client, ana, business, "Joao");
        var gone = await AddProfessionalAsync(client, ana, business, "Gone");
        var onlyHidden = await AddProfessionalAsync(client, ana, business, "OnlyHidden");
        await AssignAsync(client, ana, business, joao, cut);
        await AssignAsync(client, ana, business, gone, cut);
        await AssignAsync(client, ana, business, gone, lonely);
        await AssignAsync(client, ana, business, onlyHidden, hidden);
        await DeactivateAsync(client, ana, "services", business, hidden);
        await DeactivateAsync(client, ana, "professionals", business, gone);
        var plain = await TokenAsync(client, "client@example.com");

        var body = await (await OfferedAsync(client, business, plain)).Content.ReadFromJsonAsync<JsonElement>();

        var services = body.GetProperty("services").EnumerateArray().ToList();
        Assert.Equal([cut, lonely], services.Select(s => s.GetProperty("id").GetGuid()));
        Assert.Equal([joao], services[0].GetProperty("professionals").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.Empty(services[1].GetProperty("professionals").EnumerateArray());
    }

    [Fact]
    public async Task A_business_without_services_returns_an_empty_list()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var plain = await TokenAsync(client, "client@example.com");

        var response = await OfferedAsync(client, business, plain);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("services").EnumerateArray());
    }

    [Fact]
    public async Task An_unknown_business_returns_404_and_a_malformed_id_returns_400()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var plain = await TokenAsync(client, "client@example.com");

        var missing = await OfferedAsync(client, Guid.NewGuid(), plain);
        var malformed = await OfferedAsync(client, "not-a-guid", plain);

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);
        Assert.Equal("catalog.not_found.business", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_the_route_returns_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var response = await OfferedAsync(client, Guid.NewGuid(), null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_owner_routes_stay_owner_only_and_still_return_inactive_data()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");
        var service = await AddServiceAsync(client, ana, business, "Cut");
        await DeactivateAsync(client, ana, "services", business, service);
        var plain = await TokenAsync(client, "client@example.com");

        var asClient = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{business}/services", plain);
        var asOwner = await SendAsync(client, HttpMethod.Get, $"{BusinessesRoute}/{business}/services", ana);

        Assert.Equal(HttpStatusCode.Forbidden, asClient.StatusCode);
        var items = (await asOwner.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
        Assert.False(items.Single().GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task The_read_counter_records_success_and_not_found_with_only_the_outcome_tag()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var reads = new MetricCollector<long>(factory.Services.GetRequiredService<IMeterFactory>(), "Slotify.Catalog", "slotify.catalog.offered_services_reads");
        var ana = await TokenAsync(client, "ana@example.com", "owner");
        var business = await RegisterBusinessAsync(client, ana, "Acme");

        await OfferedAsync(client, business, ana);
        await OfferedAsync(client, Guid.NewGuid(), ana);

        var measurements = reads.GetMeasurementSnapshot();
        Assert.All(measurements, m => Assert.Equal(["outcome"], m.Tags.Keys));
        Assert.Equal(["not_found", "success"], measurements.Select(m => (string)m.Tags["outcome"]!).Order());
    }

    [Fact]
    public async Task The_openapi_document_describes_the_route_with_bearer_security()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty($"{BusinessesRoute}/{{businessId}}/offered-services").GetProperty("get");
        var responses = operation.GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "404", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), status);
        }

        Assert.False(responses.TryGetProperty("403", out _));
        Assert.Equal(["Bearer"], operation.GetProperty("security").EnumerateArray().SelectMany(r => r.EnumerateObject()).Select(p => p.Name));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("OfferedServicesResponse", out _));
    }
}
