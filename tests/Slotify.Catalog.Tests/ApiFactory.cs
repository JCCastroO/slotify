using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Catalog.Tests;

internal static class ApiFactory
{
    private const string TestSigningKey = "test-only-signing-key-not-for-production-0123456789";

    private const string TestWebhookSecret = "test-only-pix-webhook-secret-not-for-production-0123456789";

    public static WebApplicationFactory<Program> Create(string environment, string? connectionString = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Cleanup:Enabled", "false");
            builder.UseSetting("Booking:ExpiryJob:Enabled", "false");
            builder.UseSetting("Booking:Outbox:Enabled", "false");
            builder.UseSetting("Payments:Outbox:Enabled", "false");
            builder.UseSetting("Identity:Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("Payments:Webhook:SigningSecret", TestWebhookSecret);
            builder.UseSetting("RateLimiting:Register:PermitLimit", "10000");
            builder.UseSetting("RateLimiting:SignIn:PermitLimit", "10000");
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:slotify", connectionString);
            }
        });
}
