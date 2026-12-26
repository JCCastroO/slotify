using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class HealthRealKestrelTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Public_urls_stay_bound_and_ready_answers_only_on_the_internal_port()
    {
        var publicPort = FreePort();
        var internalPort = FreePort();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("Booking:ExpiryJob:Enabled", "false");
            builder.UseSetting("Booking:Outbox:Enabled", "false");
            builder.UseSetting("Payments:Outbox:Enabled", "false");
            builder.UseSetting("Identity:Jwt:SigningKey", "test-only-signing-key-not-for-production-0123456789");
            builder.UseSetting("Payments:Webhook:SigningSecret", ApiFactory.TestWebhookSecret);
            builder.UseSetting("ConnectionStrings:slotify", postgres.CreateDatabaseAsync().GetAwaiter().GetResult());
            builder.UseSetting("urls", $"http://127.0.0.1:{publicPort}");
            builder.UseSetting("Health:InternalPort", internalPort.ToString());
        });
        factory.UseKestrel();
        factory.StartServer();
        using var client = new HttpClient();

        var live = await client.GetAsync($"http://127.0.0.1:{publicPort}/health/live");
        var readyOnInternal = await client.GetAsync($"http://127.0.0.1:{internalPort}/health/ready");
        var readyOnPublic = await client.GetAsync($"http://127.0.0.1:{publicPort}/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, readyOnInternal.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, readyOnPublic.StatusCode);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
