using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Slotify.Api.Errors;

namespace Slotify.Api.Health;

internal static class HealthEndpoints
{
    public const string ReadyTag = "ready";

    private const string DefaultUrl = "http://localhost:5000";

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(3);

    public static IServiceCollection AddReadinessChecks(this IServiceCollection services)
    {
        services.AddOptions<HealthOptions>().BindConfiguration(HealthOptions.SectionName);
        services.AddHostedService<ReadinessChecksGuard>();
        services.AddOptions<HealthCheckServiceOptions>().Configure(options =>
        {
            foreach (var registration in options.Registrations.Where(IsDatabaseCheck))
            {
                registration.Tags.Add(ReadyTag);
                registration.Timeout = ReadyTimeout;
            }
        });
        return services;
    }

    public static WebApplicationBuilder ListenOnInternalHealthPort(this WebApplicationBuilder builder)
    {
        if (builder.Configuration.GetSection(HealthOptions.SectionName).Get<HealthOptions>()?.InternalPort is not { } port)
        {
            return builder;
        }

        var internalUrl = $"http://*:{port}";
        var configuration = builder.Configuration;
        if (configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
        {
            configuration["Kestrel:Endpoints:Health:Url"] = internalUrl;
        }
        else if (!string.IsNullOrWhiteSpace(configuration[WebHostDefaults.ServerUrlsKey]))
        {
            builder.WebHost.UseUrls($"{configuration[WebHostDefaults.ServerUrlsKey]};{internalUrl}");
        }
        else if (!string.IsNullOrWhiteSpace(configuration["HTTP_PORTS"]) || !string.IsNullOrWhiteSpace(configuration["HTTPS_PORTS"]))
        {
            configuration["HTTP_PORTS"] = string.Join(';', new[] { configuration["HTTP_PORTS"], port.ToString() }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }
        else
        {
            builder.WebHost.UseUrls($"{DefaultUrl};{internalUrl}");
        }

        return builder;
    }

    public static IApplicationBuilder UseInternalHealthPort(this IApplicationBuilder app)
    {
        var port = app.ApplicationServices.GetRequiredService<IOptions<HealthOptions>>().Value.InternalPort;
        return app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Extensions.ReadyPath) && (port is null || context.Connection.LocalPort != port))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            return next(context);
        });
    }

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks(Extensions.LivePath, new HealthCheckOptions
            {
                Predicate = registration => registration.Tags.Contains(Extensions.LiveTag),
                ResponseWriter = (context, report) => WriteStatusAsync(context, report, countFailure: false),
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        app.MapHealthChecks(Extensions.ReadyPath, new HealthCheckOptions
            {
                Predicate = registration => registration.Tags.Contains(ReadyTag),
                ResponseWriter = (context, report) => WriteStatusAsync(context, report, countFailure: true),
            })
            .AllowAnonymous()
            .ExcludeFromDescription();

        return app;
    }

    private static bool IsDatabaseCheck(HealthCheckRegistration registration) =>
        registration.Name.Contains("DbContext", StringComparison.Ordinal);

    private static Task WriteStatusAsync(HttpContext context, HealthReport report, bool countFailure)
    {
        if (countFailure && report.Status == HealthStatus.Unhealthy)
        {
            context.RequestServices.GetRequiredService<ApiMetrics>().ReadinessFailed();
        }

        context.Response.ContentType = "text/plain";
        return context.Response.WriteAsync(report.Status.ToString());
    }
}

internal sealed class ReadinessChecksGuard(IOptions<HealthCheckServiceOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        options.Value.Registrations.Any(registration => registration.Tags.Contains(HealthEndpoints.ReadyTag))
            ? Task.CompletedTask
            : throw new InvalidOperationException("No readiness check is registered: /health/ready would report ready without touching the database.");

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
