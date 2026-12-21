using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Hosting;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class TemplateLeftoverTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Weatherforecast_route_is_gone()
    {
        await using var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/weatherforecast");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Weatherforecast_is_absent_from_the_openapi_document()
    {
        await using var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var json = await client.GetStringAsync("/swagger/v1/swagger.json");

        var paths = JsonSerializer.Deserialize<JsonElement>(json).GetProperty("paths");
        Assert.DoesNotContain(paths.EnumerateObject(), p => p.Name.Contains("weatherforecast", StringComparison.OrdinalIgnoreCase));
    }
}
