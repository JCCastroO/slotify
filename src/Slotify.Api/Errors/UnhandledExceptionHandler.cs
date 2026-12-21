using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Slotify.Api.Errors;

internal sealed class UnhandledExceptionHandler(ApiMetrics metrics, ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public const string ErrorCode = "unexpected";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Unhandled exception while processing {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);

        var activity = Activity.Current;
        activity?.AddException(exception);
        activity?.SetStatus(ActivityStatusCode.Error);

        metrics.FailedResult(StatusCodes.Status500InternalServerError, ErrorCode);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = ResultProblemMapper.UnexpectedTitle,
            Type = ResultProblemMapper.UnexpectedType,
            Detail = ResultProblemMapper.UnexpectedDetail,
            Instance = httpContext.Request.Path,
            Extensions =
            {
                ["code"] = ErrorCode,
                ["traceId"] = activity?.TraceId.ToString() ?? httpContext.TraceIdentifier,
            },
        };

        await httpContext.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", cancellationToken);
        return true;
    }
}
