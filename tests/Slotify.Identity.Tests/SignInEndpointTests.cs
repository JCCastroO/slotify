using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class SignInEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/sign-in";

    private const string RegisterRoute = "/v1/identity/register";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync(CapturingLoggerProvider? logs = null)
    {
        var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        return logs is null
            ? factory
            : factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
    }

    private static Task<HttpResponseMessage> Register(HttpClient client, string email = "ana@example.com") =>
        client.PostAsJsonAsync(RegisterRoute, new { email, password = Password });

    [Fact]
    public async Task Correct_credentials_return_200_with_a_bearer_token_whose_signature_and_claims_validate()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var registered = await (await Register(client)).Content.ReadFromJsonAsync<JsonElement>();
        var before = DateTimeOffset.UtcNow;

        var response = await client.PostAsJsonAsync(Route, new { email = " Ana@Example.COM ", password = Password });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["accessToken", "expiresAt", "tokenType"], body.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("Bearer", body.GetProperty("tokenType").GetString());
        var expiresAt = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange(expiresAt, before.AddMinutes(59), before.AddMinutes(61));

        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(body.GetProperty("accessToken").GetString()!, new TokenValidationParameters
        {
            ValidIssuer = "slotify",
            ValidAudience = "slotify-api",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.TestSigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            RoleClaimType = "role",
        });
        Assert.True(validation.IsValid, validation.Exception?.Message);
        var token = (JsonWebToken)validation.SecurityToken;
        Assert.Equal(registered.GetProperty("id").GetString(), token.Subject);
        Assert.Equal(["client"], token.Claims.Where(claim => claim.Type == "role").Select(claim => claim.Value));
        Assert.DoesNotContain(token.Claims, claim => claim.Value.Contains("ana@example.com", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expiresAt.ToUnixTimeSeconds(), new DateTimeOffset(token.ValidTo).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Wrong_password_unknown_email_and_malformed_email_return_the_same_401_apart_from_trace_id()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        await Register(client);

        var wrongPassword = await client.PostAsJsonAsync(Route, new { email = "ana@example.com", password = Password + "x" });
        var unknown = await client.PostAsJsonAsync(Route, new { email = "nobody@example.com", password = Password });
        var malformed = await client.PostAsJsonAsync(Route, new { email = "not-an-email", password = Password });

        foreach (var response in new[] { wrongPassword, unknown, malformed })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(["Bearer"], response.Headers.WwwAuthenticate.Select(header => header.ToString()));
        }

        var bodies = new List<string>();
        foreach (var response in new[] { wrongPassword, unknown, malformed })
        {
            var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            Assert.False(string.IsNullOrEmpty(node["traceId"]?.GetValue<string>()));
            node.Remove("traceId");
            bodies.Add(node.ToJsonString());
        }

        Assert.Single(bodies.Distinct());
        var problem = JsonNode.Parse(bodies[0])!;
        Assert.Equal("identity.unauthorized.invalid_credentials", problem["code"]!.GetValue<string>());
        Assert.Equal(401, problem["status"]!.GetValue<int>());
        Assert.Equal("Authentication failed.", problem["title"]!.GetValue<string>());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.2", problem["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("""{"email":"ana@example.com"}""")]
    [InlineData("""{"password":"Tr0ub4dor&3-horse"}""")]
    public async Task Missing_fields_or_empty_body_return_400(string json)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        await Register(client);

        var response = await client.PostAsync(Route, new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("identity.validation.sign_in_invalid", body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("ana@example.com")]
    [InlineData("nobody@example.com")]
    public async Task Password_over_128_characters_returns_the_same_400_whether_or_not_the_email_exists(string email)
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        await Register(client);

        var response = await client.PostAsJsonAsync(Route, new { email, password = new string('p', 129) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["password"], body.GetProperty("errors").EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task Logs_never_contain_the_password_email_or_token()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = await StartAsync(logs);
        using var client = factory.CreateClient();
        const string secret = "Sup3r-Secret-Passw0rd!";
        await client.PostAsJsonAsync(RegisterRoute, new { email = "private.person@example.com", password = secret });

        var ok = await client.PostAsJsonAsync(Route, new { email = "private.person@example.com", password = secret });
        await client.PostAsJsonAsync(Route, new { email = "private.person@example.com", password = secret + "x" });
        await client.PostAsJsonAsync(Route, new { email = "other.person@example.com", password = secret });

        var token = (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        var text = logs.All();
        Assert.Contains("signed in", text);
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain(token, text);
        Assert.DoesNotContain("person@example.com", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Swagger_lists_the_route_with_200_400_and_401()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var responses = document.GetProperty("paths").GetProperty(Route).GetProperty("post").GetProperty("responses");
        foreach (var status in new[] { "200", "400", "401", "429" })
        {
            Assert.True(responses.TryGetProperty(status, out _), $"Missing response {status}");
        }
    }

    [Fact]
    public void Endpoint_declares_200_400_401_429_and_500()
    {
        using var factory = ApiFactory.Create(Environments.Production);
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == Route);

        var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode);

        Assert.Equal([200, 400, 401, 429, 500], produced.Order());
    }
}
