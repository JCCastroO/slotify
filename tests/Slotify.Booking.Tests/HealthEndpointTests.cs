using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class HealthEndpointTests(PostgresFixture postgres)
{
    private const int InternalPort = 18081;
    private const string PortHeader = "X-Test-Local-Port";
    private const string Live = "/health/live";
    private const string Ready = "/health/ready";

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task Live_returns_ok_in_every_environment(string environment)
    {
        await using var factory = ApiFactory.Create(environment, environment == Environments.Development ? await postgres.CreateDatabaseAsync() : null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(Live);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/alive")]
    public async Task Old_health_paths_are_gone(string path)
    {
        await using var factory = ApiFactory.Create(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Ready_returns_ok_on_the_internal_port_when_the_database_answers()
    {
        await using var factory = Internal(Environments.Production, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.SendAsync(InternalRequest(Ready));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(443)]
    [InlineData(5150)]
    public async Task Ready_is_not_reachable_through_the_public_endpoint(int? localPort)
    {
        await using var factory = Internal(Environments.Production, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, Ready);
        if (localPort is { } port)
        {
            request.Headers.Add(PortHeader, port.ToString());
        }

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Ready_is_not_reachable_when_no_internal_port_is_configured()
    {
        await using var factory = ApiFactory.Create(Environments.Production, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var response = await client.SendAsync(InternalRequest(Ready));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Ready_is_not_rate_limited()
    {
        await using var factory = Internal(Environments.Production, "Host=127.0.0.1;Port=1;Database=unused")
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.Configure<HealthCheckServiceOptions>(options =>
                {
                    options.Registrations.Clear();
                    options.Registrations.Add(new HealthCheckRegistration(
                        "stub", _ => new StubHealthCheck(), failureStatus: null, tags: ["ready"]));
                })));
        using var client = factory.CreateClient();

        for (var i = 0; i < 30; i++)
        {
            var response = await client.SendAsync(InternalRequest(Ready));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Every_module_db_context_has_a_ready_check()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        _ = factory.CreateClient();

        var names = factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(registration => registration.Tags.Contains("ready"))
            .Select(registration => registration.Name)
            .ToList();

        foreach (var context in new[] { "BookingDbContext", "CatalogDbContext", "PaymentsDbContext", "NotificationsDbContext", "IdentityDbContext" })
        {
            Assert.Single(names, name => name.EndsWith(context, StringComparison.Ordinal));
        }

        Assert.Equal(5, names.Count);
    }

    [Fact]
    public async Task Startup_fails_when_no_ready_check_is_registered()
    {
        await using var factory = ApiFactory.Create(Environments.Production)
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.Configure<HealthCheckServiceOptions>(options => options.Registrations.Clear())));

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    private sealed class StubHealthCheck : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(HealthCheckResult.Healthy());
    }

    [Fact]
    public async Task With_the_database_stopped_ready_returns_503_within_five_seconds_and_live_returns_200()
    {
        await using var container = new PostgreSqlBuilder("postgres:17").Build();
        await container.StartAsync();
        await using var factory = Internal(Environments.Production, container.GetConnectionString());
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(InternalRequest(Ready))).StatusCode);
        await container.StopAsync();
        var failures = 0L;
        using var listener = FailureListener(() => Interlocked.Increment(ref failures));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ready = await client.SendAsync(InternalRequest(Ready));
        clock.Stop();
        var live = await client.GetAsync(Live);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Ready took {clock.Elapsed}.");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(1, Interlocked.Read(ref failures));
    }

    [Fact]
    public async Task Bodies_carry_only_the_status_text_even_when_the_database_is_down()
    {
        var connectionString = "Host=127.0.0.1;Port=1;Username=secret-user;Password=secret-pass;Database=secret-db;Timeout=1";
        await using var factory = Internal(Environments.Production, connectionString);
        using var client = factory.CreateClient();

        var ready = await client.SendAsync(InternalRequest(Ready));
        var live = await client.GetAsync(Live);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", await live.Content.ReadAsStringAsync());
        Assert.Equal("text/plain", ready.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(Live)]
    [InlineData(Ready)]
    public async Task Health_endpoints_allow_anonymous_access(string route)
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        _ = factory.CreateClient();

        var endpoint = factory.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Single(candidate => candidate.RoutePattern.RawText == route);

        Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>());
    }

    [Fact]
    public async Task Health_routes_are_not_in_the_swagger_document()
    {
        await using var factory = Internal(Environments.Development, await postgres.CreateDatabaseAsync());
        using var client = factory.CreateClient();

        var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));

        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name);
        Assert.DoesNotContain(paths, path => path.StartsWith("/health", StringComparison.Ordinal));
    }

    private static HttpRequestMessage InternalRequest(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(PortHeader, InternalPort.ToString());
        return request;
    }

    private static MeterListener FailureListener(Action onFailure)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "slotify.api.readiness_failures")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => onFailure());
        listener.Start();
        return listener;
    }

    private static WebApplicationFactory<Program> Internal(string environment, string connectionString) =>
        ApiFactory.Create(environment, connectionString).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Health:InternalPort", InternalPort.ToString());
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, LocalPortFilter>());
        });

    private sealed class LocalPortFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(PortHeader, out var value) && int.TryParse(value, out var port))
                {
                    context.Connection.LocalPort = port;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
