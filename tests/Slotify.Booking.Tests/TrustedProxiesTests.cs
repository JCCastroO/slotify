using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Slotify.Api.Networking;

namespace Slotify.Booking.Tests;

public class TrustedProxiesTests
{
    private const string EndpointRouteBuilderKey = "__EndpointRouteBuilder";

    private sealed record Observed(string? RemoteAddress, string Scheme, string ClientKey, string? ForwardedFor);

    private static WebApplicationFactory<Program> Create(
        string? sender,
        LogCapture? logs = null,
        params (string Key, string Value)[] settings) =>
        ApiFactory.Create(Environments.Production).WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new ObservingFilter(sender)));
            if (logs is not null)
            {
                builder.ConfigureLogging(logging => logging.AddProvider(logs));
            }
        });

    private static async Task<Observed> ObserveAsync(
        WebApplicationFactory<Program> factory,
        string? forwardedFor = null,
        string? forwardedProto = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/test/observe");
        if (forwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        }

        if (forwardedProto is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", forwardedProto);
        }

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<Observed>(await response.Content.ReadAsStringAsync(), JsonSerializerOptions.Web)!;
    }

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

            return string.Join('\n', messages);
        }
    }

    [Fact]
    public async Task Test_server_has_no_remote_address_and_uses_the_shared_key()
    {
        await using var factory = Create(sender: null);

        var observed = await ObserveAsync(factory);

        Assert.Null(observed.RemoteAddress);
        Assert.Equal(ClientKey.Unknown, observed.ClientKey);
    }

    [Fact]
    public async Task Without_trusted_proxies_forwarded_headers_have_no_effect()
    {
        await using var factory = Create("203.0.113.9");

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1", forwardedProto: "https");

        Assert.Equal("203.0.113.9", observed.RemoteAddress);
        Assert.Equal("203.0.113.9", observed.ClientKey);
        Assert.Equal("http", observed.Scheme);
        Assert.Equal("198.51.100.1", observed.ForwardedFor);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public async Task Without_trusted_proxies_a_loopback_sender_is_not_trusted(string sender)
    {
        await using var factory = Create(sender);

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1", forwardedProto: "https");

        Assert.Equal("http", observed.Scheme);
        Assert.Equal(ClientKey.From(IPAddress.Parse(sender)), observed.ClientKey);
    }

    [Fact]
    public async Task Loopback_is_not_trusted_even_when_other_proxies_are_configured()
    {
        await using var factory = Create("127.0.0.1", settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1", forwardedProto: "https");

        Assert.Equal("127.0.0.1", observed.ClientKey);
        Assert.Equal("http", observed.Scheme);
    }

    [Fact]
    public async Task Framework_default_trusted_entries_are_cleared()
    {
        await using var factory = Create(sender: null, settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>().Value;

        Assert.Equal([IPAddress.Parse("10.0.0.1")], options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Fact]
    public async Task Trusted_address_is_allowed_to_set_the_client_address_and_scheme()
    {
        await using var factory = Create("10.0.0.1", settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1", forwardedProto: "https");

        Assert.Equal("198.51.100.1", observed.RemoteAddress);
        Assert.Equal("198.51.100.1", observed.ClientKey);
        Assert.Equal("https", observed.Scheme);
    }

    [Fact]
    public async Task Trusted_network_is_allowed_to_set_the_client_address()
    {
        await using var factory = Create("10.20.30.40", settings: ("TrustedProxies:Networks:0", "10.0.0.0/8"));

        var observed = await ObserveAsync(factory, forwardedFor: "2001:db8:1:2::77");

        Assert.Equal("2001:db8:1:2::/64", observed.ClientKey);
    }

    [Fact]
    public async Task Untrusted_sender_cannot_set_the_client_address_or_scheme()
    {
        await using var factory = Create("203.0.113.9", settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1", forwardedProto: "https");

        Assert.Equal("203.0.113.9", observed.ClientKey);
        Assert.Equal("http", observed.Scheme);
    }

    [Fact]
    public async Task Sender_outside_the_trusted_network_is_not_trusted()
    {
        await using var factory = Create("11.0.0.1", settings: ("TrustedProxies:Networks:0", "10.0.0.0/8"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1");

        Assert.Equal("11.0.0.1", observed.ClientKey);
    }

    [Fact]
    public async Task Forged_extra_entry_is_ignored_with_the_default_forward_limit()
    {
        await using var factory = Create("10.0.0.1", settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));

        var observed = await ObserveAsync(factory, forwardedFor: "1.1.1.1, 198.51.100.1");

        Assert.Equal("198.51.100.1", observed.ClientKey);
    }

    [Fact]
    public async Task Chain_stops_at_the_first_untrusted_hop_even_with_a_higher_forward_limit()
    {
        await using var factory = Create(
            "10.0.0.1",
            settings: [("TrustedProxies:Addresses:0", "10.0.0.1"), ("TrustedProxies:ForwardLimit", "2")]);

        var observed = await ObserveAsync(factory, forwardedFor: "1.1.1.1, 198.51.100.1, 10.0.0.9");

        Assert.Equal("10.0.0.9", observed.ClientKey);
    }

    [Fact]
    public async Task Forward_limit_allows_one_more_hop()
    {
        await using var factory = Create(
            "10.0.0.1",
            settings: [("TrustedProxies:Networks:0", "10.0.0.0/8"), ("TrustedProxies:ForwardLimit", "2")]);

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1, 10.0.0.9");

        Assert.Equal("198.51.100.1", observed.ClientKey);
    }

    [Fact]
    public async Task Ipv4_mapped_sender_matches_an_ipv4_trusted_entry()
    {
        await using var factory = Create("::ffff:10.0.0.1", settings: ("TrustedProxies:Addresses:0", "10.0.0.1"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1");

        Assert.Equal("198.51.100.1", observed.ClientKey);
    }

    [Fact]
    public async Task Ipv4_mapped_sender_matches_an_ipv4_trusted_network()
    {
        await using var factory = Create("::ffff:10.1.2.3", settings: ("TrustedProxies:Networks:0", "10.0.0.0/8"));

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1");

        Assert.Equal("198.51.100.1", observed.ClientKey);
    }

    [Fact]
    public async Task Ipv4_sender_matches_a_trusted_entry_written_in_mapped_form()
    {
        await using var factory = Create(
            "10.0.0.2",
            settings: [("TrustedProxies:Addresses:0", "::ffff:10.0.0.1"), ("TrustedProxies:Networks:0", "::ffff:10.0.0.0/104")]);

        var observed = await ObserveAsync(factory, forwardedFor: "198.51.100.1");

        Assert.Equal("198.51.100.1", observed.ClientKey);
    }

    [Theory]
    [InlineData("TrustedProxies:Addresses:0", "not-an-ip")]
    [InlineData("TrustedProxies:Addresses:0", "")]
    [InlineData("TrustedProxies:Networks:0", "10.0.0.0")]
    [InlineData("TrustedProxies:Networks:0", "0.0.0.0/0")]
    [InlineData("TrustedProxies:Networks:0", "::/0")]
    [InlineData("TrustedProxies:Networks:0", "::ffff:0:0/96")]
    public void Api_fails_at_startup_for_an_invalid_or_all_covering_entry(string key, string value)
    {
        var failure = StartupFailure(Create(null, settings: (key, value)));

        Assert.Contains(key[..^2], failure);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("many")]
    public void Api_fails_at_startup_for_a_forward_limit_out_of_range(string limit)
    {
        var failure = StartupFailure(Create(null, settings: [("TrustedProxies:Addresses:0", "10.0.0.1"), ("TrustedProxies:ForwardLimit", limit)]));

        Assert.Contains("ForwardLimit", failure);
    }

    [Fact]
    public void Api_fails_at_startup_when_the_automatic_forwarded_headers_mode_is_enabled()
    {
        var failure = StartupFailure(Create(null, settings: ("FORWARDEDHEADERS_ENABLED", "true")));

        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED", failure);
        Assert.Contains("TrustedProxies", failure);
    }

    [Fact]
    public async Task Forwarded_for_without_trusted_proxies_logs_one_warning_per_process_without_the_address()
    {
        var logs = new LogCapture();
        await using var factory = Create("203.0.113.9", logs);

        await ObserveAsync(factory, forwardedFor: "198.51.100.77");
        await ObserveAsync(factory, forwardedFor: "198.51.100.78");

        var warning = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Category.EndsWith(nameof(UntrustedForwardedHeaderWarning)));
        Assert.DoesNotContain("198.51.100", warning.Text);
        Assert.DoesNotContain("203.0.113", warning.Text);
        Assert.DoesNotContain(logs.Entries, entry => entry.Text.Contains("198.51.100") || entry.Text.Contains("203.0.113"));
    }

    [Fact]
    public async Task No_warning_without_the_forwarded_for_header()
    {
        var logs = new LogCapture();
        await using var factory = Create("203.0.113.9", logs);

        await ObserveAsync(factory);

        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Category.EndsWith(nameof(UntrustedForwardedHeaderWarning)));
    }

    [Fact]
    public async Task No_warning_when_a_proxy_is_trusted()
    {
        var logs = new LogCapture();
        await using var factory = Create("203.0.113.9", logs, ("TrustedProxies:Addresses:0", "10.0.0.1"));

        await ObserveAsync(factory, forwardedFor: "198.51.100.1");

        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Category.EndsWith(nameof(UntrustedForwardedHeaderWarning)));
    }

    internal sealed class LogCapture : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, string Text)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Capture(LogCapture owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries)
                {
                    owner.Entries.Add((category, logLevel, formatter(state, exception) + exception));
                }
            }
        }
    }

    private sealed class ObservingFilter(string? sender) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = sender is null ? null : IPAddress.Parse(sender);
                return nextMiddleware(context);
            });
            next(app);
            var routes = (IEndpointRouteBuilder)app.Properties[EndpointRouteBuilderKey]!;
            routes.DataSources.Add(new ObserveEndpoint());
        };
    }

    private sealed class ObserveEndpoint : EndpointDataSource
    {
        private readonly RouteEndpoint[] endpoints =
        [
            new(
                context => context.Response.WriteAsJsonAsync(new Observed(
                    context.Connection.RemoteIpAddress?.ToString(),
                    context.Request.Scheme,
                    ClientKey.From(context),
                    context.Request.Headers["X-Forwarded-For"].ToString() is { Length: > 0 } header ? header : null)),
                RoutePatternFactory.Parse("/test/observe"),
                order: 0,
                EndpointMetadataCollection.Empty,
                "observe"),
        ];

        public override IReadOnlyList<Endpoint> Endpoints => endpoints;

        public override IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
