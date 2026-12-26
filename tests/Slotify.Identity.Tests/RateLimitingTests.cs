using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Slotify.Identity.Application;

namespace Slotify.Identity.Tests;

[Collection(PostgresCollection.Name)]
public class RateLimitingTests(PostgresFixture postgres)
{
    private const string RegisterRoute = "/v1/identity/register";

    private const string SignInRoute = "/v1/identity/sign-in";

    internal const string ClientHeader = "X-Test-Client";

    private const string Password = "Tr0ub4dor&3-horse";

    private static WebApplicationFactory<Program> Configure(
        WebApplicationFactory<Program> factory,
        CapturingLoggerProvider? logs = null,
        CountingHasher? hasher = null,
        params (string Key, string Value)[] settings) =>
        factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new ClientFilter());
                if (hasher is not null)
                {
                    var descriptor = services.Single(service => service.ServiceType == typeof(IPasswordHasher));
                    services.Remove(descriptor);
                    services.AddSingleton<IPasswordHasher>(provider =>
                    {
                        hasher.Inner = (IPasswordHasher)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
                        return hasher;
                    });
                }
            });
            if (logs is not null)
            {
                builder.ConfigureLogging(logging => logging.AddProvider(logs));
            }
        });

    private static WebApplicationFactory<Program> Limited(
        CapturingLoggerProvider? logs = null,
        CountingHasher? hasher = null,
        string? connectionString = null,
        params (string Key, string Value)[] settings) =>
        Configure(
            ApiFactory.Create(connectionString is null ? Environments.Production : Environments.Development, connectionString),
            logs,
            hasher,
            settings);

    private static async Task<HttpResponseMessage> Post(HttpClient client, string route, string client_ = "203.0.113.1", object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body ?? new { email = "", password = "" }) };
        request.Headers.Add(ClientHeader, client_);
        return await client.SendAsync(request);
    }

    private static readonly (string, string)[] RegisterOne =
    [
        ("RateLimiting:Register:PermitLimit", "1"),
        ("RateLimiting:Register:Window", "00:00:30"),
    ];

    private static readonly (string, string)[] SignInOne =
    [
        ("RateLimiting:SignIn:PermitLimit", "1"),
        ("RateLimiting:SignIn:Window", "00:00:30"),
    ];

    [Fact]
    public async Task Requests_under_the_limit_reach_the_endpoint()
    {
        await using var factory = Limited(settings: [("RateLimiting:Register:PermitLimit", "3")]);
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, RegisterRoute)).StatusCode);
        }
    }

    [Fact]
    public async Task Request_over_the_limit_is_429_problem_details_with_code_trace_id_and_retry_after()
    {
        await using var factory = Limited(settings: [("RateLimiting:Register:PermitLimit", "1"), ("RateLimiting:Register:Window", "00:00:30")]);
        using var client = factory.CreateClient();
        await Post(client, RegisterRoute);

        var response = await Post(client, RegisterRoute);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal("Too many requests.", body.GetProperty("title").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc6585#section-4", body.GetProperty("type").GetString());
        Assert.Equal(RegisterRoute, body.GetProperty("instance").GetString());
        Assert.Equal("rate_limited", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        var retryAfter = Assert.Single(response.Headers.GetValues("Retry-After"));
        Assert.Equal("30", retryAfter);
    }

    [Fact]
    public async Task Retry_after_is_at_least_one_second_for_a_sub_second_remainder()
    {
        await using var factory = Limited(settings: [("RateLimiting:SignIn:PermitLimit", "1"), ("RateLimiting:SignIn:Window", "00:00:01")]);
        using var client = factory.CreateClient();
        await Post(client, SignInRoute);

        var response = await Post(client, SignInRoute);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    [Theory]
    [InlineData(RegisterRoute, "Register")]
    [InlineData(SignInRoute, "SignIn")]
    public async Task The_same_client_can_call_again_after_the_window_by_waiting_the_retry_after(string route, string section)
    {
        await using var factory = Limited(settings: [($"RateLimiting:{section}:PermitLimit", "1"), ($"RateLimiting:{section}:Window", "00:00:02")]);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, route)).StatusCode);
        var rejected = await Post(client, route);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);

        var wait = TimeSpan.FromSeconds(int.Parse(rejected.Headers.GetValues("Retry-After").Single()));
        await Task.Delay(wait + TimeSpan.FromMilliseconds(500));

        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, route)).StatusCode);
    }

    [Theory]
    [InlineData(RegisterRoute, "Register")]
    [InlineData(SignInRoute, "SignIn")]
    public async Task Two_clients_do_not_affect_each_other(string route, string section)
    {
        await using var factory = Limited(settings: [($"RateLimiting:{section}:PermitLimit", "1"), ($"RateLimiting:{section}:Window", "00:00:30")]);
        using var client = factory.CreateClient();
        await Post(client, route, "203.0.113.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, route, "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, route, "203.0.113.2")).StatusCode);
    }

    [Fact]
    public async Task Clients_in_the_same_ipv6_network_share_a_limit()
    {
        await using var factory = Limited(settings: RegisterOne);
        using var client = factory.CreateClient();
        await Post(client, RegisterRoute, "2001:db8:1:2::1");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, RegisterRoute, "2001:db8:1:2:ffff::9")).StatusCode);
    }

    [Fact]
    public async Task Register_limit_does_not_affect_sign_in_and_the_other_way_round()
    {
        await using var factory = Limited(settings: [.. RegisterOne, .. SignInOne]);
        using var client = factory.CreateClient();

        await Post(client, RegisterRoute);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, RegisterRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, SignInRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, SignInRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Post(client, RegisterRoute)).StatusCode);
    }

    [Fact]
    public async Task Rejected_register_does_not_reach_the_handler_so_no_password_is_hashed()
    {
        var hasher = new CountingHasher();
        await using var factory = Limited(hasher: hasher, connectionString: await postgres.CreateDatabaseAsync(), settings: RegisterOne);
        using var client = factory.CreateClient();
        var accepted = await Post(client, RegisterRoute, body: new { email = "ana@example.com", password = Password });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var hashedBefore = hasher.Calls;

        var rejected = await Post(client, RegisterRoute, body: new { email = "bia@example.com", password = Password });

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal(1, hashedBefore);
        Assert.Equal(hashedBefore, hasher.Calls);
    }

    [Fact]
    public async Task Rejected_sign_in_does_not_reach_the_handler_so_no_password_is_verified()
    {
        var hasher = new CountingHasher();
        await using var factory = Limited(hasher: hasher, connectionString: await postgres.CreateDatabaseAsync(), settings: SignInOne);
        using var client = factory.CreateClient();
        await Post(client, RegisterRoute, body: new { email = "ana@example.com", password = Password });
        Assert.Equal(HttpStatusCode.OK, (await Post(client, SignInRoute, body: new { email = "ana@example.com", password = Password })).StatusCode);
        var callsBefore = hasher.Calls;

        var rejected = await Post(client, SignInRoute, body: new { email = "ana@example.com", password = Password });

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal(callsBefore, hasher.Calls);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/v1/booking/ping")]
    public async Task Other_endpoints_are_never_limited(string path)
    {
        await using var factory = Limited(settings: [.. RegisterOne, .. SignInOne]);
        using var client = factory.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            await Post(client, RegisterRoute);
        }

        for (var i = 0; i < 30; i++)
        {
            var response = await client.GetAsync(path);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
        }
    }

    [Fact]
    public async Task Me_endpoint_is_not_limited()
    {
        await using var factory = Limited(settings: RegisterOne);
        using var client = factory.CreateClient();

        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/identity/me")).StatusCode);
        }
    }

    [Fact]
    public async Task Rejections_are_counted_by_route_only_and_also_as_failed_results_without_email_or_address_in_logs()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = Limited(logs, settings: [.. RegisterOne, .. SignInOne]);
        using var client = factory.CreateClient();
        using var listener = new RejectionListener(factory.Services.GetRequiredService<IMeterFactory>());
        await Post(client, RegisterRoute, "198.51.100.77", new { email = "secret@example.com", password = Password });

        await Post(client, RegisterRoute, "198.51.100.77", new { email = "secret@example.com", password = Password });
        await Post(client, SignInRoute, "198.51.100.77");
        await Post(client, SignInRoute, "198.51.100.77");

        Assert.Equal(
            [("/v1/identity/register", 1L), ("/v1/identity/sign-in", 1L)],
            listener.Rejections);
        Assert.All(listener.RejectionTagKeys, keys => Assert.Equal(["route"], keys));
        Assert.Equal([(429, "rate_limited"), (429, "rate_limited")], listener.Failed.Where(failed => failed.Status == 429));
        var text = logs.All();
        Assert.DoesNotContain("secret@example.com", text);
        Assert.DoesNotContain("198.51.100.77", text);
    }

    [Theory]
    [InlineData("Register", "PermitLimit", "0")]
    [InlineData("Register", "PermitLimit", "10001")]
    [InlineData("Register", "PermitLimit", "many")]
    [InlineData("SignIn", "PermitLimit", "-5")]
    [InlineData("SignIn", "PermitLimit", "10001")]
    [InlineData("Register", "Window", "00:00:00")]
    [InlineData("Register", "Window", "00:00:00.5")]
    [InlineData("Register", "Window", "1.00:00:01")]
    [InlineData("SignIn", "Window", "00:00:00")]
    [InlineData("SignIn", "Window", "soon")]
    [InlineData("PixWebhook", "PermitLimit", "0")]
    [InlineData("PixWebhook", "Window", "1.00:00:01")]
    public void Api_fails_at_startup_for_an_invalid_value(string route, string property, string value)
    {
        var key = $"RateLimiting:{route}:{property}";
        using var factory = Limited(settings: (key, value));

        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(key.Contains("PermitLimit") ? $"RateLimiting:{route}:PermitLimit" : $"RateLimiting:{route}:Window", Flatten(failure));
    }

    [Theory]
    [InlineData("Register", "PermitLimit", "1")]
    [InlineData("Register", "PermitLimit", "10000")]
    [InlineData("SignIn", "Window", "00:00:01")]
    [InlineData("SignIn", "Window", "1.00:00:00")]
    public void Api_starts_with_the_bounds(string route, string property, string value)
    {
        using var factory = Limited(settings: ($"RateLimiting:{route}:{property}", value));

        using var client = factory.CreateClient();
    }

    private static string Flatten(Exception failure)
    {
        var messages = new List<string>();
        for (Exception? current = failure; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join('\n', messages);
    }

    internal sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(ClientHeader, out var value) && IPAddress.TryParse(value.ToString(), out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class CountingHasher : IPasswordHasher
    {
        private int calls;

        public IPasswordHasher Inner { get; set; } = null!;

        public int Calls => Volatile.Read(ref calls);

        public string DummyHash => Inner.DummyHash;

        public string Hash(string password)
        {
            Interlocked.Increment(ref calls);
            return Inner.Hash(password);
        }

        public bool Verify(string passwordHash, string password)
        {
            Interlocked.Increment(ref calls);
            return Inner.Verify(passwordHash, password);
        }
    }

    private sealed class RejectionListener : IDisposable
    {
        private readonly MeterListener listener = new();

        public RejectionListener(IMeterFactory meterFactory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Slotify.Api" && ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Name is "slotify.api.rate_limited_requests" or "slotify.api.failed_results")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                var pairs = tags.ToArray();
                lock (this)
                {
                    if (instrument.Name == "slotify.api.rate_limited_requests")
                    {
                        Rejections.Add(((string)pairs.Single(tag => tag.Key == "route").Value!, value));
                        RejectionTagKeys.Add(pairs.Select(tag => tag.Key).Order().ToArray());
                    }
                    else
                    {
                        Failed.Add((Convert.ToInt32(pairs.Single(tag => tag.Key == "status_code").Value), (string)pairs.Single(tag => tag.Key == "error_code").Value!));
                    }
                }
            });
            listener.Start();
        }

        public List<(string Route, long Value)> Rejections { get; } = [];

        public List<string[]> RejectionTagKeys { get; } = [];

        public List<(int Status, string Code)> Failed { get; } = [];

        public void Dispose() => listener.Dispose();
    }
}
