using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class SignInBlockEndpointTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/sign-in";

    private const string RegisterRoute = "/v1/identity/register";

    private const string Password = "Tr0ub4dor&3-horse";

    private async Task<WebApplicationFactory<Program>> StartAsync(CapturingLoggerProvider? logs = null)
    {
        var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync())
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RateLimitingTests.ClientFilter>());
                if (logs is not null)
                {
                    builder.ConfigureLogging(logging => logging.AddProvider(logs));
                }
            });
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(RegisterRoute, new { email = "ana@example.com", password = Password })).StatusCode);
        return factory;
    }

    private static async Task<HttpResponseMessage> SignIn(HttpClient client, string email, string password, string address = "203.0.113.1")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(new { email, password }) };
        request.Headers.Add(RateLimitingTests.ClientHeader, address);
        return await client.SendAsync(request);
    }

    private static async Task FailFiveTimes(HttpClient client, string email = "ana@example.com", string address = "203.0.113.1")
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(client, email, "wrong", address)).StatusCode);
        }
    }

    [Fact]
    public async Task After_five_failures_the_sixth_attempt_is_429_even_with_the_correct_password()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        await FailFiveTimes(client);

        var response = await SignIn(client, "ana@example.com", Password);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var retryAfter = int.Parse(Assert.Single(response.Headers.GetValues("Retry-After")));
        Assert.InRange(retryAfter, 899, 900);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal("Too many requests.", body.GetProperty("title").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc6585#section-4", body.GetProperty("type").GetString());
        Assert.Equal(Route, body.GetProperty("instance").GetString());
        Assert.Equal("identity.rate_limited.sign_in_blocked", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        Assert.Empty(response.Headers.WwwAuthenticate);
    }

    [Fact]
    public async Task The_same_email_from_another_client_can_still_sign_in()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        await FailFiveTimes(client);

        Assert.Equal(HttpStatusCode.OK, (await SignIn(client, "ana@example.com", Password, "203.0.113.2")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(client, "ana@example.com", Password)).StatusCode);
    }

    [Fact]
    public async Task A_successful_sign_in_clears_the_count()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        for (var i = 0; i < 4; i++)
        {
            await SignIn(client, "ana@example.com", "wrong");
        }

        Assert.Equal(HttpStatusCode.OK, (await SignIn(client, "ana@example.com", Password)).StatusCode);
        await FailFiveTimes(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(client, "ana@example.com", Password)).StatusCode);
    }

    [Fact]
    public async Task Existing_unknown_and_malformed_emails_are_blocked_with_the_same_response_apart_from_trace_id_and_retry_after()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var responses = new List<HttpResponseMessage>();
        foreach (var email in new[] { "ana@example.com", "nobody@example.com", "not-an-email" })
        {
            await FailFiveTimes(client, email);
            responses.Add(await SignIn(client, email, Password));
        }

        var bodies = new List<string>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Single(response.Headers.GetValues("Retry-After"));
            var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            Assert.False(string.IsNullOrEmpty(node["traceId"]?.GetValue<string>()));
            node.Remove("traceId");
            bodies.Add(node.ToJsonString());
        }

        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task Case_and_spaces_in_the_email_do_not_give_extra_attempts()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();
        foreach (var email in new[] { "ana@example.com", "ANA@EXAMPLE.COM", " ana@example.com ", "Ana@Example.com", "  ANA@example.com" })
        {
            await SignIn(client, email, "wrong");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(client, " Ana@example.com", Password)).StatusCode);
    }

    [Fact]
    public async Task Blocked_attempts_are_counted_without_email_address_or_password_in_logs_or_tags()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = await StartAsync(logs);
        using var client = factory.CreateClient();
        using var signIns = new OutcomeListener(factory.Services.GetRequiredService<IMeterFactory>(), "slotify.identity.sign_ins");
        await FailFiveTimes(client, "ana@example.com", "198.51.100.77");

        await SignIn(client, "ana@example.com", Password + "!", "198.51.100.77");

        Assert.Equal(1, signIns.Outcomes.Count(outcome => outcome.Outcome == "blocked"));
        var text = logs.All();
        Assert.DoesNotContain("ana@example.com", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("198.51.100.77", text);
        Assert.DoesNotContain(Password, text);
    }

    [Fact]
    public async Task Swagger_keeps_429_on_sign_in_and_describes_both_causes()
    {
        await using var factory = await StartAsync();
        using var client = factory.CreateClient();

        var document = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var operation = document.GetProperty("paths").GetProperty(Route).GetProperty("post");
        Assert.True(operation.GetProperty("responses").TryGetProperty("429", out _));
        var description = operation.GetProperty("description").GetString();
        Assert.Contains("too many requests to this route", description);
        Assert.Contains("rate_limited", description);
        Assert.Contains("identity.rate_limited.sign_in_blocked", description);
        Assert.Contains("Retry-After", description);
    }
}
