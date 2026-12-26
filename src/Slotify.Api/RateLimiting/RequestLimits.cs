using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Slotify.Api.Errors;
using Slotify.Api.Networking;

namespace Slotify.Api.RateLimiting;

internal static class RequestLimits
{
    public const string RegisterPolicy = "register";

    public const string SignInPolicy = "sign-in";

    public const string PixWebhookPolicy = "pix-webhook";

    public const string ErrorCode = "rate_limited";

    public const string Title = "Too many requests.";

    public const string ProblemType = "https://tools.ietf.org/html/rfc6585#section-4";

    public static IServiceCollection AddRequestLimits(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<RateLimitingOptions>, RateLimitingOptionsValidator>();
        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration(RateLimitingOptions.SectionName)
            .ValidateOnStart();
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<RateLimitingOptions>>(Configure);
        return services;
    }

    private static void Configure(RateLimiterOptions options, IOptions<RateLimitingOptions> limits)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = WriteRejectionAsync;
        options.AddPolicy(RegisterPolicy, context => Partition(context, limits.Value.Register));
        options.AddPolicy(SignInPolicy, context => Partition(context, limits.Value.SignIn));
        options.AddPolicy(PixWebhookPolicy, context => Partition(context, limits.Value.PixWebhook));
    }

    private static RateLimitPartition<string> Partition(HttpContext context, RouteLimitOptions limit) =>
        RateLimitPartition.GetFixedWindowLimiter(ClientKey.From(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit.PermitLimit,
            Window = limit.Window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unknown";

        var metrics = http.RequestServices.GetRequiredService<ApiMetrics>();
        metrics.RateLimited(route);
        metrics.FailedResult(StatusCodes.Status429TooManyRequests, ErrorCode);

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = RetryAfterSeconds(context.Lease).ToString(System.Globalization.CultureInfo.InvariantCulture);

        await TypedResults.Problem(new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = Title,
            Type = ProblemType,
            Detail = "Too many requests from this client. Try again later.",
            Instance = http.Request.Path,
            Extensions =
            {
                ["code"] = ErrorCode,
                ["traceId"] = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier,
            },
        }).ExecuteAsync(http);
    }

    public static int RetryAfterSeconds(TimeSpan wait) => Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));

    private static int RetryAfterSeconds(RateLimitLease lease) =>
        lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? RetryAfterSeconds(retryAfter)
            : 1;
}
