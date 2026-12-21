using System.Diagnostics.Metrics;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Slotify.Identity.Tests;

internal static class AuthTestHost
{
    private const string GlobalEndpointRouteBuilderKey = "__EndpointRouteBuilder";

    public static WebApplicationFactory<Program> Create(string environment, string? connectionString = null) =>
        ApiFactory.Create(environment, connectionString).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, TestEndpointsFilter>()));

    public static string Token(
        IReadOnlyCollection<string> roles,
        string key = ApiFactory.TestSigningKey,
        string algorithm = SecurityAlgorithms.HmacSha256,
        string issuer = "slotify",
        string audience = "slotify-api",
        TimeSpan? age = null,
        TimeSpan? lifetime = null,
        bool signed = true,
        string? subject = "",
        bool includeSubject = true)
    {
        var issuedAt = DateTime.UtcNow - (age ?? TimeSpan.Zero);
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                .. includeSubject ? [new Claim("sub", string.IsNullOrEmpty(subject) ? Guid.NewGuid().ToString() : subject)] : Array.Empty<Claim>(),
                .. roles.Select(role => new Claim("role", role)),
            ]),
            Issuer = issuer,
            Audience = audience,
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires = issuedAt + (lifetime ?? TimeSpan.FromMinutes(60)),
            SigningCredentials = signed
                ? new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), algorithm)
                : null,
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public static HttpRequestMessage Get(string path, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    public static List<(int Status, string Code)> ListenToFailedResults(WebApplicationFactory<Program> factory)
    {
        var measurements = new List<(int, string)>();
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Slotify.Api" && ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Name == "slotify.api.failed_results")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var status = 0;
            var code = "";
            foreach (var tag in tags)
            {
                if (tag.Key == "status_code") status = (int)tag.Value!;
                if (tag.Key == "error_code") code = (string)tag.Value!;
            }

            lock (measurements)
            {
                measurements.Add((status, code));
            }
        });
        listener.Start();
        return measurements;
    }

    private sealed class TestEndpointsFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            var routes = (IEndpointRouteBuilder)app.Properties[GlobalEndpointRouteBuilderKey]!;
            routes.DataSources.Add(new TestEndpoints());
        };
    }

    private sealed class TestEndpoints : EndpointDataSource
    {
        private readonly RouteEndpoint[] endpoints =
        [
            Route("/test/client", new AuthorizeAttribute("client")),
            Route("/test/professional", new AuthorizeAttribute("professional")),
            Route("/test/owner", new AuthorizeAttribute("owner")),
            Route("/test/authenticated", new AuthorizeAttribute()),
            Route("/test/anonymous", new AllowAnonymousAttribute()),
        ];

        public override IReadOnlyList<Endpoint> Endpoints => endpoints;

        public override IChangeToken GetChangeToken() => NullChangeToken.Singleton;

        private static RouteEndpoint Route(string pattern, object metadata) => new(
            context => context.Response.WriteAsync("ok"),
            RoutePatternFactory.Parse(pattern),
            order: 0,
            new EndpointMetadataCollection(metadata),
            pattern);
    }
}
