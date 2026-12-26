using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slotify.Identity.Tests;

internal static class ApiFactory
{
    public const string TestSigningKey = "test-only-signing-key-not-for-production-0123456789";

    public const string TestWebhookSecret = "test-only-pix-webhook-secret-not-for-production-0123456789";

    public const string RaisedPermitLimit = "10000";

    public static WebApplicationFactory<Program> Create(string environment, string? connectionString = null, string? signingKey = TestSigningKey) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Cleanup:Enabled", "false");
            builder.UseSetting("Booking:ExpiryJob:Enabled", "false");
            builder.UseSetting("Booking:Outbox:Enabled", "false");
            builder.UseSetting("Payments:Outbox:Enabled", "false");
            builder.UseSetting("Payments:Webhook:SigningSecret", TestWebhookSecret);
            builder.UseSetting("RateLimiting:Register:PermitLimit", RaisedPermitLimit);
            builder.UseSetting("RateLimiting:SignIn:PermitLimit", RaisedPermitLimit);
            if (signingKey is not null)
            {
                builder.UseSetting("Identity:Jwt:SigningKey", signingKey);
            }

            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:slotify", connectionString);
            }
        });
}
