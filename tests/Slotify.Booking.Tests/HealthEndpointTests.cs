using System.Net;
using Microsoft.Extensions.Hosting;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class HealthEndpointTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/alive")]
    public async Task Health_endpoints_return_ok_in_development(string path)
    {
        await using var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/alive")]
    [InlineData("/health", "Staging")]
    public async Task Health_endpoints_are_not_exposed_outside_development(string path, string environment = "Production")
    {
        await using var factory = ApiFactory.Create(environment);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
