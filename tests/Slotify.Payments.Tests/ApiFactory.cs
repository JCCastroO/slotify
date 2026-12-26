using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Payments.Tests;

internal static class ApiFactory
{
    internal const string TestSigningKey = "test-only-signing-key-not-for-production-0123456789";

    internal const string TestWebhookSecret = "test-only-pix-webhook-secret-not-for-production-0123456789";

    public static WebApplicationFactory<Program> Create(string environment, string? connectionString = null, string? webhookSecret = TestWebhookSecret) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Cleanup:Enabled", "false");
            builder.UseSetting("Booking:ExpiryJob:Enabled", "false");
            builder.UseSetting("Booking:Outbox:Enabled", "false");
            builder.UseSetting("Payments:Outbox:Enabled", "false");
            builder.UseSetting("Identity:Jwt:SigningKey", TestSigningKey);
            if (webhookSecret is not null)
            {
                builder.UseSetting("Payments:Webhook:SigningSecret", webhookSecret);
            }

            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:slotify", connectionString);
            }
        });
}
