using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class RegisterMalformedRequestTests(PostgresFixture postgres)
{
    private const string Route = "/v1/identity/register";

    private const string Secret = "Sup3r-Secret-Passw0rd!";

    private const string Email = "private.person@example.com";

    public static TheoryData<string> Environment => new() { Environments.Development, Environments.Production };

    [Theory]
    [MemberData(nameof(Environment))]
    public async Task Malformed_json_returns_400_problem_details_without_leaking_the_body(string environment)
    {
        var (status, contentType, body, logs) = await PostAsync(environment, $"{{not json {Secret} {Email}", "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("application/problem+json", contentType);
        AssertNoLeak(body, logs);
    }

    [Theory]
    [MemberData(nameof(Environment))]
    public async Task Text_plain_body_returns_415_problem_details_without_leaking_the_body(string environment)
    {
        var (status, contentType, body, logs) = await PostAsync(environment, $"{Email} {Secret}", "text/plain");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        Assert.Equal("application/problem+json", contentType);
        AssertNoLeak(body, logs);
    }

    private static void AssertNoLeak(string body, CapturingLoggerProvider logs)
    {
        Assert.DoesNotContain(Secret, body);
        Assert.DoesNotContain("private.person", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, logs.All());
        Assert.DoesNotContain("private.person", logs.All(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(HttpStatusCode Status, string? ContentType, string Body, CapturingLoggerProvider Logs)> PostAsync(
        string environment, string content, string mediaType)
    {
        var logs = new CapturingLoggerProvider();
        var connectionString = environment == Environments.Development ? await postgres.CreateDatabaseAsync() : null;
        await using var factory = ApiFactory.Create(environment, connectionString)
            .WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));
        using var client = factory.CreateClient();

        var response = await client.PostAsync(Route, new StringContent(content, Encoding.UTF8, mediaType));

        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync(), logs);
    }
}
