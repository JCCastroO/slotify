using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class IdentityLogRedactionTests(PostgresFixture postgres)
{
    private const string Email = "ana.log.redaction@example.com";

    private const string Password = "Tr0ub4dor&3-horse";

    private const string OtherPassword = "An0ther-S3cret-pass";

    private const string WrongPassword = "Wr0ng-S3cret-guess";

    private const string AttackerClient = "198.51.100.200";

    private static readonly IReadOnlyList<(string Name, Func<IdentityCallSession, Task> Run)> Scenarios =
    [
        ("register succeeds", s => s.Expect(s.Post("register", Email, Password), HttpStatusCode.Created)),
        ("register conflicts on a duplicate email", s => s.Expect(s.Post("register", Email, OtherPassword), HttpStatusCode.Conflict)),
        ("sign-in succeeds", async s => s.Token = await s.SignInForToken()),
        ("sign-in fails with a wrong password", s => s.Expect(s.Post("sign-in", Email, WrongPassword), HttpStatusCode.Unauthorized)),
        ("sign-in fails with an unknown email", s => s.Expect(s.Post("sign-in", "nobody.log@example.com", WrongPassword), HttpStatusCode.Unauthorized)),
        ("sign-in is locked out after repeated failures", async s =>
        {
            for (var i = 0; i < 5; i++)
            {
                await s.Expect(s.Post("sign-in", Email, WrongPassword, AttackerClient), HttpStatusCode.Unauthorized);
            }

            await s.Expect(s.Post("sign-in", Email, Password, AttackerClient), HttpStatusCode.TooManyRequests);
        }),
        ("me returns the current user", s => s.Expect(s.Get("me", s.Token), HttpStatusCode.OK)),
        ("me rejects a missing token", s => s.Expect(s.Get("me", null), HttpStatusCode.Unauthorized)),
    ];

    private static readonly string[] Secrets = [Email, "nobody.log@example.com", Password, OtherPassword, WrongPassword, ApiFactory.TestSigningKey];

    [Fact]
    public async Task No_log_record_from_any_category_contains_a_password_a_token_or_an_email()
    {
        var logs = new LogRecorder();
        await using var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync())
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Logging:LogLevel:Default", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
                builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RateLimitingTests.ClientFilter>());
                builder.ConfigureLogging(logging => logging.AddProvider(logs));
            });
        using var client = factory.CreateClient();
        var session = new IdentityCallSession(client);

        foreach (var (_, run) in Scenarios)
        {
            await run(session);
        }

        var secrets = Secrets.Append(session.Token!).ToList();
        Assert.False(string.IsNullOrEmpty(session.Token));
        Assert.NotEmpty(logs.Records);
        var categories = logs.Records.Select(record => record.Category).Distinct().ToList();
        Assert.Contains(categories, category => category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        Assert.Contains(categories, category => category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        foreach (var record in logs.Records)
        {
            foreach (var secret in secrets)
            {
                Assert.False(record.Text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"[{record.Category}] log record leaks a secret ({Redact(secret)}): {record.Text}");
            }
        }
    }

    [Fact]
    public void Every_scenario_has_a_unique_name()
    {
        Assert.Equal(Scenarios.Count, Scenarios.Select(scenario => scenario.Name).Distinct().Count());
    }

    private static string Redact(string secret) => secret.Length <= 4 ? "****" : secret[..2] + "..." + secret[^2..];

    private sealed class IdentityCallSession(HttpClient client)
    {
        public string? Token { get; set; }

        public Task<HttpResponseMessage> Post(string route, string email, string password, string address = "203.0.113.1")
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/identity/{route}") { Content = JsonContent.Create(new { email, password }) };
            request.Headers.Add(RateLimitingTests.ClientHeader, address);
            return client.SendAsync(request);
        }

        public Task<HttpResponseMessage> Get(string route, string? token) => client.SendAsync(AuthTestHost.Get($"/v1/identity/{route}", token));

        public async Task Expect(Task<HttpResponseMessage> response, HttpStatusCode expected)
        {
            using var result = await response;
            Assert.Equal(expected, result.StatusCode);
        }

        public async Task<string> SignInForToken()
        {
            using var response = await Post("sign-in", Email, Password);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("accessToken").GetString()!;
        }
    }

    private sealed class LogRecorder : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();

        public List<(string Category, string Text)> Records { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Recorder(this, categoryName);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;

        public void Dispose()
        {
        }

        private sealed class Recorder(LogRecorder owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner.scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var parts = new List<string> { formatter(state, exception), state?.ToString() ?? string.Empty, exception?.ToString() ?? string.Empty };
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    parts.AddRange(pairs.Select(pair => $"{pair.Key}={pair.Value}"));
                }

                owner.scopes.ForEachScope(
                    (scope, list) =>
                    {
                        list.Add(scope?.ToString() ?? string.Empty);
                        if (scope is IEnumerable<KeyValuePair<string, object?>> scopePairs)
                        {
                            list.AddRange(scopePairs.Select(pair => $"{pair.Key}={pair.Value}"));
                        }
                    },
                    parts);
                lock (owner.Records)
                {
                    owner.Records.Add((category, string.Join('\n', parts)));
                }
            }
        }
    }
}
