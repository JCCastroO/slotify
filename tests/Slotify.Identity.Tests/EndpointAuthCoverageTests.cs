using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Slotify.Identity.Tests;

public class EndpointAuthCoverageTests
{
    private const int InternalPort = 18082;
    private const string PortHeader = "X-Test-Local-Port";

    private static RouteEndpoint Endpoint(string route, params object[] metadata) => new(
        _ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0, new EndpointMetadataCollection(metadata), route);

    [Fact]
    public void The_rule_flags_endpoints_that_are_anonymous_and_not_allow_listed_or_have_no_rule()
    {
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
            Endpoint("/swagger", new AllowAnonymousAttribute()),
            Endpoint("/swaggerfoo", new AllowAnonymousAttribute()),
            Endpoint("/health/ready/extra", new AllowAnonymousAttribute()),
            Endpoint("/v1/payments/webhooks/pix", new AllowAnonymousAttribute()),
            Endpoint("/v1/payments/dev/pix/{txid}/pay", new AllowAnonymousAttribute()),
        };

        Assert.Equal(
            ["/health/ready/extra", "/swaggerfoo", "/v1/fake/bare-authorize", "/v1/fake/no-rule", "/v1/fake/open", "/v1/payments/dev/pix/{txid}/pay"],
            EndpointAuthCoverage.FindViolations(endpoints));
        Assert.DoesNotContain("/v1/payments/dev/pix/{txid}/pay", EndpointAuthCoverage.FindViolations(endpoints, development: true));
    }

    [Fact]
    public void The_allow_list_holds_only_the_agreed_public_routes_and_keeps_ready_internal()
    {
        Assert.Equal(
            ["/v1/identity/register", "/v1/identity/sign-in", "/v1/booking/ping", "/health/live", "/v1/payments/webhooks/pix"],
            EndpointAuthCoverage.PublicRoutes);
        Assert.Equal(["/v1/payments/dev/pix/{txid}/pay"], EndpointAuthCoverage.DevelopmentOnlyPublicRoutes);
        Assert.Equal(["/swagger"], EndpointAuthCoverage.PublicRoutePrefixes);
        Assert.DoesNotContain("/health/ready", EndpointAuthCoverage.PublicRoutes);
        Assert.Equal(["/health/ready"], EndpointAuthCoverage.InternalRoutes);
    }

    [Fact]
    public async Task Internal_routes_are_hidden_on_the_public_port_and_reachable_on_the_internal_port()
    {
        await using var factory = ApiFactory.Create(Environments.Production).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Health:InternalPort", InternalPort.ToString());
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, LocalPortFilter>());
        });
        using var client = factory.CreateClient();

        foreach (var route in EndpointAuthCoverage.InternalRoutes)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);

            using var internalRequest = new HttpRequestMessage(HttpMethod.Get, route);
            internalRequest.Headers.Add(PortHeader, InternalPort.ToString());
            Assert.NotEqual(HttpStatusCode.NotFound, (await client.SendAsync(internalRequest)).StatusCode);
        }
    }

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
