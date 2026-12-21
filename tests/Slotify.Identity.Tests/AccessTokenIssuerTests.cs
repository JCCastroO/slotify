using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Slotify.Identity.Domain;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

internal sealed class ControllableClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public class AccessTokenIssuerTests
{
    private const string Key = "unit-test-signing-key-0123456789-abcdef";

    private static readonly DateTimeOffset Start = new(2027, 3, 4, 10, 30, 15, TimeSpan.Zero);

    private static (AccessTokenIssuer Issuer, ControllableClock Clock) Create(Action<JwtOptions>? configure = null)
    {
        var options = new JwtOptions { SigningKey = Key };
        configure?.Invoke(options);
        var clock = new ControllableClock(Start);
        return (new AccessTokenIssuer(Options.Create(options), clock), clock);
    }

    private static JsonWebToken Read(string token) => new JsonWebTokenHandler().ReadJsonWebToken(token);

    [Fact]
    public void Token_is_hs256_with_the_registered_claims_and_the_user_id_as_subject()
    {
        var (issuer, _) = Create();
        var userId = Guid.CreateVersion7();

        var token = Read(issuer.Issue(userId, [Role.Client]).Value);

        Assert.Equal("HS256", token.Alg);
        Assert.Equal("slotify", token.Issuer);
        Assert.Equal(["slotify-api"], token.Audiences);
        Assert.Equal(userId.ToString(), token.Subject);
        Assert.True(Guid.TryParse(token.Id, out _));
    }

    [Fact]
    public void Time_claims_come_from_the_clock_and_the_default_lifetime_is_sixty_minutes()
    {
        var (issuer, _) = Create();

        var result = issuer.Issue(Guid.NewGuid(), [Role.Client]);
        var token = Read(result.Value);

        var unixStart = Start.ToUnixTimeSeconds();
        Assert.Equal(unixStart, new DateTimeOffset(token.IssuedAt).ToUnixTimeSeconds());
        Assert.Equal(unixStart, new DateTimeOffset(token.ValidFrom).ToUnixTimeSeconds());
        Assert.Equal(unixStart + 3600, new DateTimeOffset(token.ValidTo).ToUnixTimeSeconds());
        Assert.Equal(Start + TimeSpan.FromMinutes(60), result.ExpiresAt);
    }

    [Fact]
    public void Expiry_follows_the_clock_and_the_configured_lifetime_and_drops_sub_second_precision()
    {
        var (issuer, clock) = Create(options => options.AccessTokenLifetime = TimeSpan.FromMinutes(5));
        clock.Now = Start.AddMilliseconds(900).AddHours(2);

        var result = issuer.Issue(Guid.NewGuid(), [Role.Client]);

        var expected = Start.AddHours(2).AddMinutes(5);
        Assert.Equal(expected, result.ExpiresAt);
        Assert.Equal(expected.ToUnixTimeSeconds(), new DateTimeOffset(Read(result.Value).ValidTo).ToUnixTimeSeconds());
    }

    [Fact]
    public void Each_role_becomes_one_role_claim()
    {
        var (issuer, _) = Create();

        var token = Read(issuer.Issue(Guid.NewGuid(), [Role.Client, Role.Owner, Role.Professional]).Value);

        Assert.Equal(["client", "owner", "professional"], token.Claims.Where(c => c.Type == "role").Select(c => c.Value).Order());
    }

    [Fact]
    public void A_single_role_is_still_a_role_claim()
    {
        var (issuer, _) = Create();

        var token = Read(issuer.Issue(Guid.NewGuid(), [Role.Client]).Value);

        Assert.Equal("client", Assert.Single(token.Claims, c => c.Type == "role").Value);
    }

    [Fact]
    public void Token_carries_only_the_expected_claims_and_no_email()
    {
        var (issuer, _) = Create();

        var token = Read(issuer.Issue(Guid.NewGuid(), [Role.Client, Role.Owner]).Value);

        var allowed = new[] { "iss", "aud", "sub", "jti", "iat", "nbf", "exp", "role" };
        Assert.All(token.Claims, claim => Assert.Contains(claim.Type, allowed));
        Assert.DoesNotContain(token.Claims, claim => claim.Type.Contains("email", StringComparison.OrdinalIgnoreCase) || claim.Value.Contains('@'));
    }

    [Fact]
    public void Every_token_has_its_own_jti()
    {
        var (issuer, _) = Create();
        var userId = Guid.NewGuid();

        var first = Read(issuer.Issue(userId, [Role.Client]).Value);
        var second = Read(issuer.Issue(userId, [Role.Client]).Value);

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void Issuer_and_audience_come_from_the_options()
    {
        var (issuer, _) = Create(options =>
        {
            options.Issuer = "other-issuer";
            options.Audience = "other-audience";
        });

        var token = Read(issuer.Issue(Guid.NewGuid(), [Role.Client]).Value);

        Assert.Equal("other-issuer", token.Issuer);
        Assert.Equal(["other-audience"], token.Audiences);
    }

    [Fact]
    public async Task Signature_validates_with_the_key_and_not_with_another()
    {
        var (issuer, _) = Create();
        var value = issuer.Issue(Guid.NewGuid(), [Role.Client]).Value;

        Assert.True((await Validate(value, Key)).IsValid);
        Assert.False((await Validate(value, "another-signing-key-0123456789-abcdefgh")).IsValid);
    }

    [Fact]
    public void The_key_is_not_part_of_the_token()
    {
        var (issuer, _) = Create();

        var result = issuer.Issue(Guid.NewGuid(), [Role.Client]);

        Assert.DoesNotContain(Key, result.Value);
        Assert.DoesNotContain(Key, result.ToString());
        Assert.DoesNotContain(result.Value, result.ToString());
    }

    private static async Task<TokenValidationResult> Validate(string token, string key) =>
        await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = "slotify",
            ValidAudience = "slotify-api",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateLifetime = false,
        });
}
