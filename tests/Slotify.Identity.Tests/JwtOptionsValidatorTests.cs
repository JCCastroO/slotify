using Microsoft.Extensions.Options;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

public class JwtOptionsValidatorTests
{
    private const string ValidKey = "0123456789abcdef0123456789abcdef";

    private static ValidateOptionsResult Validate(Action<JwtOptions> configure)
    {
        var options = new JwtOptions { SigningKey = ValidKey };
        configure(options);
        return new JwtOptionsValidator().Validate(null, options);
    }

    [Fact]
    public void Defaults_are_slotify_slotify_api_and_sixty_minutes()
    {
        var options = new JwtOptions();

        Assert.Equal("slotify", options.Issuer);
        Assert.Equal("slotify-api", options.Audience);
        Assert.Equal(TimeSpan.FromMinutes(60), options.AccessTokenLifetime);
        Assert.Null(options.SigningKey);
    }

    [Fact]
    public void Valid_options_succeed()
    {
        Assert.True(Validate(_ => { }).Succeeded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_or_blank_key_fails(string? key)
    {
        Assert.True(Validate(options => options.SigningKey = key).Failed);
    }

    [Fact]
    public void Key_length_is_measured_in_utf8_bytes()
    {
        Assert.True(Validate(options => options.SigningKey = new string('a', 31)).Failed);
        Assert.True(Validate(options => options.SigningKey = new string('a', 32)).Succeeded);
        Assert.True(Validate(options => options.SigningKey = new string('é', 15)).Failed);
        Assert.True(Validate(options => options.SigningKey = new string('é', 16)).Succeeded);
    }

    [Theory]
    [InlineData("00:01:00", true)]
    [InlineData("00:00:59", false)]
    [InlineData("00:00:00", false)]
    [InlineData("1.00:00:00", true)]
    [InlineData("1.00:00:01", false)]
    [InlineData("-01:00:00", false)]
    public void Lifetime_boundaries_are_inclusive(string lifetime, bool valid)
    {
        var result = Validate(options => options.AccessTokenLifetime = TimeSpan.Parse(lifetime));

        Assert.Equal(valid, result.Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Blank_issuer_or_audience_fails(string value)
    {
        Assert.True(Validate(options => options.Issuer = value).Failed);
        Assert.True(Validate(options => options.Audience = value).Failed);
    }

    [Fact]
    public void Failure_messages_never_contain_the_key()
    {
        var key = "short-secret-key-value";

        var result = Validate(options =>
        {
            options.SigningKey = key;
            options.AccessTokenLifetime = TimeSpan.Zero;
        });

        Assert.True(result.Failed);
        Assert.DoesNotContain(key, result.FailureMessage);
        Assert.Contains("SigningKey", result.FailureMessage);
        Assert.Contains("AccessTokenLifetime", result.FailureMessage);
    }
}
