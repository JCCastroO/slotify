using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.Identity.Application;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class JwtStartupTests(PostgresFixture postgres)
{
    private const string Secret = "do-not-leak-this-signing-key-0123456789";

    private static WebApplicationFactory<Program> Production(string? signingKey, params (string Key, string Value)[] settings) =>
        ApiFactory.Create(Environments.Production, signingKey: signingKey).WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        });

    private static string StartupFailure(WebApplicationFactory<Program> factory)
    {
        using (factory)
        {
            var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            var messages = new List<string>();
            for (Exception? current = failure; current is not null; current = current.InnerException)
            {
                messages.Add(current.Message);
            }

            return string.Join('\n', messages) + "\n" + failure;
        }
    }

    [Fact]
    public void Api_starts_with_a_valid_key_and_default_settings()
    {
        using var factory = Production(Secret);

        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

        Assert.Equal("slotify", options.Issuer);
        Assert.Equal("slotify-api", options.Audience);
        Assert.Equal(TimeSpan.FromMinutes(60), options.AccessTokenLifetime);
        Assert.NotNull(factory.Services.GetRequiredService<IAccessTokenIssuer>());
    }

    [Fact]
    public void Api_reads_the_settings_from_the_identity_jwt_section()
    {
        using var factory = Production(
            Secret,
            ("Identity:Jwt:Issuer", "custom-issuer"),
            ("Identity:Jwt:Audience", "custom-audience"),
            ("Identity:Jwt:AccessTokenLifetime", "00:15:00"));

        using var client = factory.CreateClient();
        var options = factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

        Assert.Equal("custom-issuer", options.Issuer);
        Assert.Equal("custom-audience", options.Audience);
        Assert.Equal(TimeSpan.FromMinutes(15), options.AccessTokenLifetime);
    }

    [Fact]
    public void Api_fails_at_startup_when_the_key_is_missing()
    {
        var failure = StartupFailure(Production(null));

        Assert.Contains("SigningKey", failure);
    }

    [Fact]
    public void Api_fails_at_startup_when_the_key_is_shorter_than_32_bytes_and_does_not_print_it()
    {
        var shortKey = new string('k', 31);

        var failure = StartupFailure(Production(shortKey));

        Assert.Equal(31, System.Text.Encoding.UTF8.GetByteCount(shortKey));
        Assert.Contains("SigningKey", failure);
        Assert.DoesNotContain(shortKey, failure);
    }

    [Theory]
    [InlineData("00:00:59")]
    [InlineData("1.00:00:01")]
    [InlineData("not-a-duration")]
    public void Api_fails_at_startup_when_the_lifetime_is_out_of_range_or_malformed_and_does_not_print_the_key(string lifetime)
    {
        var failure = StartupFailure(Production(Secret, ("Identity:Jwt:AccessTokenLifetime", lifetime)));

        Assert.Contains("AccessTokenLifetime", failure);
        Assert.DoesNotContain(Secret, failure);
    }

    [Fact]
    public void Api_fails_at_startup_when_the_issuer_is_blank()
    {
        var failure = StartupFailure(Production(Secret, ("Identity:Jwt:Issuer", " ")));

        Assert.Contains("Issuer", failure);
        Assert.DoesNotContain(Secret, failure);
    }

    [Fact]
    public async Task Api_fails_at_startup_in_development_too()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var factory = ApiFactory.Create(Environments.Development, connectionString, signingKey: null)
            .WithWebHostBuilder(builder => builder.UseSetting("Identity:Jwt:SigningKey", "too-short"));

        var failure = StartupFailure(factory);

        Assert.Contains("SigningKey", failure);
        Assert.DoesNotContain("too-short", failure);
    }
}
