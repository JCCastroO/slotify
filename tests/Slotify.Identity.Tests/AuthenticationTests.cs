using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Slotify.Identity.Contracts;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class AuthenticationTests(PostgresFixture postgres)
{
    private static readonly string[] Policies = ["client", "professional", "owner"];

    public static TheoryData<string, string> RoleToPolicyMatrix()
    {
        var data = new TheoryData<string, string>();
        foreach (var role in Policies)
        {
            foreach (var policy in Policies)
            {
                data.Add(role, policy);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RoleToPolicyMatrix))]
    public async Task A_policy_allows_its_role_and_denies_the_others(string role, string policy)
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get($"/test/{policy}", AuthTestHost.Token([role])));

        Assert.Equal(role == policy ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("client")]
    [InlineData("professional")]
    [InlineData("owner")]
    public async Task A_user_with_several_roles_passes_each_matching_policy(string policy)
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();
        var token = AuthTestHost.Token(["client", "professional", "owner"]);

        var response = await client.SendAsync(AuthTestHost.Get($"/test/{policy}", token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_user_holding_two_roles_is_denied_the_third_policy()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();
        var token = AuthTestHost.Token(["client", "professional"]);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthTestHost.Get("/test/client", token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthTestHost.Get("/test/professional", token))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(AuthTestHost.Get("/test/owner", token))).StatusCode);
    }

    public static TheoryData<string> RejectedTokens() => new()
    {
        { "missing" },
        { "expired" },
        { "tampered" },
        { "unsigned" },
        { "wrong_key" },
        { "wrong_algorithm" },
        { "wrong_issuer" },
        { "wrong_audience" },
        { "not_a_jwt" },
    };

    private static string? BuildRejectedToken(string kind) => kind switch
    {
        "missing" => null,
        "expired" => AuthTestHost.Token(["client"], age: TimeSpan.FromHours(2), lifetime: TimeSpan.FromHours(1)),
        "tampered" => Tamper(AuthTestHost.Token(["client"])),
        "unsigned" => AuthTestHost.Token(["client"], signed: false),
        "wrong_key" => AuthTestHost.Token(["client"], key: "another-signing-key-which-is-long-enough-0123"),
        "wrong_algorithm" => AuthTestHost.Token(["client"], key: ApiFactory.TestSigningKey + "-padding-for-hs512-0123456789abcdef", algorithm: SecurityAlgorithms.HmacSha512),
        "wrong_issuer" => AuthTestHost.Token(["client"], issuer: "someone-else"),
        "wrong_audience" => AuthTestHost.Token(["client"], audience: "another-api"),
        "not_a_jwt" => "not-a-token",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Tamper(string token)
    {
        var parts = token.Split('.');
        var payload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1])).Replace("\"client\"", "\"owner\"");
        return $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";
    }

    [Theory]
    [MemberData(nameof(RejectedTokens))]
    public async Task A_rejected_token_returns_401_problem_details_with_a_challenge_and_no_reason(string kind)
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();
        var measurements = AuthTestHost.ListenToFailedResults(factory);

        var response = await client.SendAsync(AuthTestHost.Get("/test/client", BuildRejectedToken(kind)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        var text = await response.Content.ReadAsStringAsync();
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal(401, body.GetProperty("status").GetInt32());
        Assert.Equal("unauthorized", body.GetProperty("code").GetString());
        Assert.Equal("/test/client", body.GetProperty("instance").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.2", body.GetProperty("type").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        foreach (var hint in new[] { "expire", "signature", "issuer", "audience", "algorithm", "invalid", "IDX" })
        {
            Assert.DoesNotContain(hint, text, StringComparison.OrdinalIgnoreCase);
        }

        lock (measurements)
        {
            Assert.Equal([(401, "unauthorized")], measurements);
        }
    }

    [Fact]
    public async Task An_anonymous_request_to_an_authenticated_only_endpoint_returns_401()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get("/test/authenticated", null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_valid_token_without_the_role_returns_403_problem_details_and_is_counted()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();
        var measurements = AuthTestHost.ListenToFailedResults(factory);

        var response = await client.SendAsync(AuthTestHost.Get("/test/owner", AuthTestHost.Token(["client"])));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        Assert.Equal(403, body.GetProperty("status").GetInt32());
        Assert.Equal("forbidden", body.GetProperty("code").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.4", body.GetProperty("type").GetString());
        Assert.Equal("/test/owner", body.GetProperty("instance").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        lock (measurements)
        {
            Assert.Equal([(403, "forbidden")], measurements);
        }
    }

    [Fact]
    public async Task A_token_that_expired_within_the_clock_skew_is_accepted_and_one_beyond_it_is_not()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();
        var hour = TimeSpan.FromHours(1);

        var withinSkew = AuthTestHost.Token(["client"], age: hour + TimeSpan.FromSeconds(10), lifetime: hour);
        var beyondSkew = AuthTestHost.Token(["client"], age: hour + TimeSpan.FromSeconds(60), lifetime: hour);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(AuthTestHost.Get("/test/client", withinSkew))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(AuthTestHost.Get("/test/client", beyondSkew))).StatusCode);
    }

    [Fact]
    public async Task Inbound_claims_are_not_remapped_so_the_role_claim_keeps_its_name()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>>()
            .Get("Bearer");

        Assert.False(options.MapInboundClaims);
        Assert.Equal("role", options.TokenValidationParameters.RoleClaimType);
        Assert.Equal([SecurityAlgorithms.HmacSha256], options.TokenValidationParameters.ValidAlgorithms);
        Assert.Equal(TimeSpan.FromSeconds(30), options.TokenValidationParameters.ClockSkew);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateLifetime);
        Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
    }

    [Fact]
    public async Task An_anonymous_endpoint_works_without_a_token()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get("/test/anonymous", null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_urls_still_return_404_without_a_token()
    {
        await using var factory = AuthTestHost.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get("/v1/does-not-exist", null));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/swagger/v1/swagger.json")]
    [InlineData("/swagger/index.html")]
    public async Task Live_health_and_swagger_work_without_a_token_in_development(string path)
    {
        await using var factory = AuthTestHost.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AuthTestHost.Get(path, null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_endpoint_has_a_policy_or_is_on_the_public_allow_list(bool development)
    {
        await using var factory = ApiFactory.Create(development ? Environments.Development : Environments.Production, development ? await postgres.CreateDatabaseAsync() : null);
        _ = factory.CreateClient();

        var endpoints = factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        Assert.Contains(endpoints, endpoint => endpoint.RoutePattern.RawText == "/v1/identity/sign-in");
        Assert.Contains(endpoints, endpoint => endpoint.RoutePattern.RawText == "/health/live");
        Assert.Contains(endpoints, endpoint => endpoint.RoutePattern.RawText == "/health/ready");
        Assert.Empty(EndpointAuthCoverage.FindViolations(endpoints));
    }

    [Fact]
    public void The_rule_flags_endpoints_that_are_anonymous_and_not_allow_listed_or_have_no_rule()
    {
        RouteEndpoint Endpoint(string route, params object[] metadata) => new(
            _ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0, new EndpointMetadataCollection(metadata), route);

        var endpoints = new[]
        {
            Endpoint("/v1/fake/open", new AllowAnonymousAttribute()),
            Endpoint("/v1/fake/no-rule"),
            Endpoint("/v1/fake/bare-authorize", new AuthorizeAttribute()),
            Endpoint("/v1/fake/guarded", new AuthorizeAttribute("owner")),
            Endpoint("/v1/identity/sign-in", new AllowAnonymousAttribute()),
            Endpoint("/health/live", new AllowAnonymousAttribute()),
            Endpoint("/health/ready", new AllowAnonymousAttribute()),
            Endpoint("/swagger/v1/swagger.json", new AllowAnonymousAttribute()),
            Endpoint("/v1/payments/webhooks/pix", new AllowAnonymousAttribute()),
        };

        Assert.Equal(["/v1/fake/bare-authorize", "/v1/fake/no-rule", "/v1/fake/open"], EndpointAuthCoverage.FindViolations(endpoints));
    }

    [Fact]
    public void The_allow_list_holds_only_the_agreed_public_routes_and_keeps_ready_internal()
    {
        Assert.Equal(
            ["/v1/identity/register", "/v1/identity/sign-in", "/v1/booking/ping", "/health/live", "/v1/payments/webhooks/pix"],
            EndpointAuthCoverage.PublicRoutes);
        Assert.Equal(["/swagger"], EndpointAuthCoverage.PublicRoutePrefixes);
        Assert.DoesNotContain("/health/ready", EndpointAuthCoverage.PublicRoutes);
        Assert.Equal(["/health/ready"], EndpointAuthCoverage.InternalRoutes);
    }

    [Fact]
    public async Task Internal_routes_are_not_reachable_on_the_public_port()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        foreach (var route in EndpointAuthCoverage.InternalRoutes)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);
        }
    }

    [Theory]
    [InlineData("/v1/identity/register")]
    [InlineData("/v1/identity/sign-in")]
    [InlineData("/v1/booking/ping")]
    public async Task Register_sign_in_and_the_booking_ping_are_anonymous(string route)
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        _ = factory.CreateClient();

        var endpoint = factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(candidate => candidate.RoutePattern.RawText == route);

        Assert.NotNull(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
    }

    [Fact]
    public void Role_constants_in_contracts_match_the_domain_roles()
    {
        Assert.Equal([IdentityRoles.Client, IdentityRoles.Professional, IdentityRoles.Owner], Role.All.Select(role => role.Value));
    }
}
