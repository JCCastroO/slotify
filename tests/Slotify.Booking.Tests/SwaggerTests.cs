using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class SwaggerTests(PostgresFixture postgres)
{
    private const string DocumentPath = "/swagger/v1/swagger.json";

    [Fact]
    public async Task Swagger_document_is_served_in_development()
    {
        var response = await GetAsync(Environments.Development, DocumentPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_ui_is_served_in_development()
    {
        var response = await GetAsync(Environments.Development, "/swagger/index.html");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(DocumentPath)]
    [InlineData("/swagger/index.html")]
    public async Task Swagger_is_not_served_in_production(string path)
    {
        var response = await GetAsync(Environments.Production, path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Document_has_a_title_and_a_description()
    {
        var document = await GetDocumentAsync();

        var info = document.GetProperty("info");
        Assert.Equal("Slotify API", info.GetProperty("title").GetString());
        Assert.Equal("v1", info.GetProperty("version").GetString());
        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("description").GetString()));
    }

    [Fact]
    public async Task Document_lists_the_v1_kebab_case_routes_and_their_problem_responses()
    {
        var document = await GetDocumentAsync();

        var paths = document.GetProperty("paths");
        Assert.Contains(paths.EnumerateObject(), p => p.Name == "/v1/booking/ping");
        var responses = paths.GetProperty("/v1/booking/ping").GetProperty("get").GetProperty("responses");
        foreach (var status in new[] { "200", "400", "404", "409", "422", "500" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }

        Assert.True(responses.GetProperty("404").GetProperty("content").TryGetProperty("application/problem+json", out _));
    }

    [Theory]
    [InlineData("BookingResponse")]
    [InlineData("CreateBookingResponse")]
    public async Task Booking_responses_list_the_four_statuses_as_an_enum(string schema)
    {
        var document = await GetDocumentAsync();

        var status = document.GetProperty("components").GetProperty("schemas").GetProperty(schema).GetProperty("properties").GetProperty("status");

        Assert.Equal(
            ["pending", "confirmed", "cancelled", "expired"],
            status.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
    }

    private async Task<JsonElement> GetDocumentAsync()
    {
        var response = await GetAsync(Environments.Development, DocumentPath);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> GetAsync(string environment, string path)
    {
        var connectionString = environment == Environments.Development ? await postgres.CreateDatabaseAsync() : null;
        await using var factory = ApiFactory.Create(environment, connectionString);
        using var client = factory.CreateClient();
        return await client.GetAsync(path);
    }
}
