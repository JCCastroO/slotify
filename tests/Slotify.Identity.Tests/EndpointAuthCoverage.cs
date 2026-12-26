using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Slotify.Identity.Tests;

internal static class EndpointAuthCoverage
{
    public static readonly IReadOnlyList<string> PublicRoutes =
    [
        "/v1/identity/register",
        "/v1/identity/sign-in",
        "/v1/booking/ping",
        "/health/live",
        // The Pix provider has no token; the HMAC signature over the raw body authenticates it.
        "/v1/payments/webhooks/pix",
    ];

    public static readonly IReadOnlyList<string> PublicRoutePrefixes = ["/swagger"];

    public static readonly IReadOnlyList<string> InternalRoutes = ["/health/ready"];

    // Public only in Development, where alone they are mapped.
    public static readonly IReadOnlyList<string> DevelopmentOnlyPublicRoutes = ["/v1/payments/dev/pix/{txid}/pay"];

    public static IReadOnlyList<string> FindViolations(IEnumerable<RouteEndpoint> endpoints, bool development = false) =>
        endpoints.Where(endpoint => !IsCovered(endpoint, development)).Select(Route).Order(StringComparer.Ordinal).ToList();

    private static bool IsCovered(RouteEndpoint endpoint, bool development)
    {
        var route = Route(endpoint);
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return IsPublic(route)
                || InternalRoutes.Contains(route, StringComparer.Ordinal)
                || (development && DevelopmentOnlyPublicRoutes.Contains(route, StringComparer.Ordinal));
        }

        return endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => !string.IsNullOrEmpty(data.Policy));
    }

    private static bool IsPublic(string route) =>
        PublicRoutes.Contains(route, StringComparer.Ordinal)
        || PublicRoutePrefixes.Any(prefix => new PathString(route).StartsWithSegments(prefix));

    private static string Route(RouteEndpoint endpoint) => endpoint.RoutePattern.RawText ?? string.Empty;
}
