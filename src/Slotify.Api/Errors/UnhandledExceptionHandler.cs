using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Slotify.Api.Errors;

internal sealed class UnhandledExceptionHandler(ApiMetrics metrics, ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public const string ErrorCode = "unexpected";

    public const string BadRequestErrorCode = "bad_request";

    private const string BadRequestDetail = "The server could not process the request.";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var activity = Activity.Current;

        if (exception is BadHttpRequestException badRequest)
        {
            logger.LogInformation(
                badRequest,
                "Bad request {StatusCode} while processing {Method} {Path}",
                badRequest.StatusCode,
                httpContext.Request.Method,
                httpContext.Request.Path);
            metrics.FailedResult(badRequest.StatusCode, BadRequestErrorCode);

            return await WriteAsync(httpContext, badRequest.StatusCode, BadRequestTitle(badRequest.StatusCode), BadRequestType(badRequest.StatusCode), BadRequestDetail, BadRequestErrorCode, activity, cancellationToken);
        }

        logger.LogError(exception, "Unhandled exception while processing {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);

        activity?.AddException(exception);
        activity?.SetStatus(ActivityStatusCode.Error);

        metrics.FailedResult(StatusCodes.Status500InternalServerError, ErrorCode);

        return await WriteAsync(
            httpContext,
            StatusCodes.Status500InternalServerError,
            ResultProblemMapper.UnexpectedTitle,
            ResultProblemMapper.UnexpectedType,
            ResultProblemMapper.UnexpectedDetail,
            ErrorCode,
            activity,
            cancellationToken);
    }

    private static string BadRequestTitle(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request is invalid.",
        StatusCodes.Status408RequestTimeout => "The request timed out.",
        StatusCodes.Status413PayloadTooLarge => "The request body is too large.",
        _ => "The request could not be processed.",
    };

    private static string BadRequestType(int status) => ResultProblemMapper.RfcBase + status switch
    {
        StatusCodes.Status400BadRequest => "15.5.1",
        StatusCodes.Status408RequestTimeout => "15.5.9",
        StatusCodes.Status413PayloadTooLarge => "15.5.14",
        StatusCodes.Status414UriTooLong => "15.5.15",
        _ => "15.5",
    };

    private static async ValueTask<bool> WriteAsync(
        HttpContext httpContext,
        int status,
        string title,
        string type,
        string detail,
        string code,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = status;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = type,
            Detail = detail,
            Instance = httpContext.Request.Path,
            Extensions =
            {
                ["code"] = code,
                ["traceId"] = activity?.TraceId.ToString() ?? httpContext.TraceIdentifier,
            },
        };

        await httpContext.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", cancellationToken);
        return true;
    }
}
