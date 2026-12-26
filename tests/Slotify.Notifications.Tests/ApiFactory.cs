using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Notifications.Tests;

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
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:slotify", connectionString);
            }
        });
}
