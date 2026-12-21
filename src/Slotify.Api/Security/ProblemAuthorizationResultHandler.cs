using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;

namespace Slotify.Api.Security;

internal sealed class ProblemAuthorizationResultHandler(ApiMetrics metrics) : IAuthorizationMiddlewareResultHandler
{
    public const string UnauthorizedCode = "unauthorized";

    public const string ForbiddenCode = "forbidden";

    private readonly AuthorizationMiddlewareResultHandler inner = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        await inner.HandleAsync(next, context, policy, authorizeResult);

        if (authorizeResult.Succeeded || context.Response.HasStarted)
        {
            return;
        }

        if (authorizeResult.Challenged)
        {
            await ChallengeAsync(context);
        }
        else if (authorizeResult.Forbidden)
        {
            await WriteAsync(context, StatusCodes.Status403Forbidden, "Access is denied.", "15.5.4", "The current user is not allowed to perform this action.", ForbiddenCode);
        }
    }

    public async Task ChallengeAsync(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = "Bearer";
        await WriteAsync(context, StatusCodes.Status401Unauthorized, "Authentication failed.", "15.5.2", "Authentication is required to access this resource.", UnauthorizedCode);
    }

    private async Task WriteAsync(HttpContext context, int status, string title, string section, string detail, string code)
    {
        metrics.FailedResult(status, code);

        context.Response.StatusCode = status;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = ResultProblemMapper.RfcBase + section,
            Detail = detail,
            Instance = context.Request.Path,
            Extensions =
            {
                ["code"] = code,
                ["traceId"] = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier,
            },
        };

        await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", context.RequestAborted);
    }
}
