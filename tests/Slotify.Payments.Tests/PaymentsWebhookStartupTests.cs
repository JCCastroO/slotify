using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;
using Slotify.Payments.Application;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class PaymentsWebhookStartupTests(PostgresFixture postgres)
{
    private const string Key = "Payments:Webhook:SigningSecret";

    private static string StartupFailure(WebApplicationFactory<Program> factory)
    {
        using (factory)
        {
            var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            return failure.ToString();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("                                        ")]
    public void Api_fails_at_startup_when_the_secret_is_missing(string? secret)
    {
        var failure = StartupFailure(ApiFactory.Create(Environments.Production, webhookSecret: secret));

        Assert.Contains($"{Key} is required.", failure);
    }

    [Fact]
    public void Api_fails_at_startup_when_the_secret_has_31_bytes_and_does_not_print_it()
    {
        var secret = new string('q', 31);

        var failure = StartupFailure(ApiFactory.Create(Environments.Production, webhookSecret: secret));

        Assert.Contains($"{Key} must be at least 32 bytes", failure);
        Assert.DoesNotContain(secret, failure);
    }

    [Theory]
    [InlineData('q', 32)]
    [InlineData('é', 16)]
    public void Api_starts_with_a_secret_of_32_utf8_bytes_and_signs_with_it(char character, int length)
    {
        var secret = new string(character, length);
        Assert.Equal(32, Encoding.UTF8.GetByteCount(secret));
        using var factory = ApiFactory.Create(Environments.Production, webhookSecret: secret);
        using var client = factory.CreateClient();
        var signer = factory.Services.GetRequiredService<PixWebhookSigner>();
        var body = "{}"u8.ToArray();

        var signed = signer.Sign(body);

        var expected = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{signed.Timestamp}.{{}}"));
        Assert.Equal(Convert.ToHexStringLower(expected), signed.Signature);
        Assert.True(signer.Verify(new StringValues(signed.Timestamp), new StringValues(signed.Signature), body).IsSuccess);
        Assert.Same(signer, factory.Services.GetRequiredService<PixWebhookSigner>());
    }

    [Fact]
    public async Task Api_fails_at_startup_in_development_too()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var failure = StartupFailure(ApiFactory.Create(Environments.Development, connectionString, webhookSecret: "too-short"));

        Assert.Contains($"{Key} must be at least 32 bytes", failure);
        Assert.DoesNotContain("too-short", failure);
    }
}
