using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Slotify.Api.Networking;

internal static class TrustedProxies
{
    public static IServiceCollection AddTrustedProxies(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<TrustedProxiesOptions>, TrustedProxiesOptionsValidator>();
        services.AddOptions<TrustedProxiesOptions>()
            .BindConfiguration(TrustedProxiesOptions.SectionName)
            .ValidateOnStart();
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<TrustedProxiesOptions>>(Configure);
        services.AddSingleton<UntrustedForwardedHeaderWarning>();
        return services;
    }

    public static IApplicationBuilder UseTrustedProxies(this IApplicationBuilder app)
    {
        app.UseForwardedHeaders();
        app.UseMiddleware<UntrustedForwardedHeaderWarning>();
        return app;
    }

    private static void Configure(ForwardedHeadersOptions options, IOptions<TrustedProxiesOptions> trusted)
    {
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        if (!trusted.Value.IsConfigured)
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
            return;
        }

        var entries = TrustedProxyEntries.Parse(trusted.Value);
        foreach (var address in entries.Addresses)
        {
            options.KnownProxies.Add(address);
        }

        foreach (var network in entries.Networks)
        {
            options.KnownIPNetworks.Add(network);
        }

        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = trusted.Value.ForwardLimit;
    }
}

internal sealed class UntrustedForwardedHeaderWarning(
    IOptions<TrustedProxiesOptions> trusted,
    ILogger<UntrustedForwardedHeaderWarning> logger) : IMiddleware
{
    private int warned;

    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!trusted.Value.IsConfigured
            && context.Request.Headers.ContainsKey("X-Forwarded-For")
            && Interlocked.Exchange(ref warned, 1) == 0)
        {
            logger.LogWarning(
                "A request carried X-Forwarded-For but no trusted proxy is configured, so the header is ignored. "
                + "Configure {Section} if the Api runs behind a proxy. This is logged once per process.",
                TrustedProxiesOptions.SectionName);
        }

        return next(context);
    }
}
