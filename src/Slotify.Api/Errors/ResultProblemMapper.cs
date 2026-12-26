using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

using Slotify.Api.RateLimiting;

namespace Slotify.Api.Errors;

internal sealed partial class ResultProblemMapper(ApiMetrics metrics, ILogger<ResultProblemMapper> logger)
{
    public const string CodeDataKey = "slotify.error.code";

    public const string FieldErrorsDataKey = "slotify.error.field_errors";

    public const string RetryAfterDataKey = "slotify.error.retry_after";

    public const string ExistingServiceIdDataKey = "slotify.error.existing_service_id";

    public const string FallbackErrorCode = "api.unexpected.unknown";

    public const string UnexpectedTitle = "An unexpected error occurred.";

    public const string UnexpectedDetail = "The server could not complete the request.";

    public const string UnexpectedSection = "15.6.1";

    public const string RfcBase = "https://tools.ietf.org/html/rfc9110#section-";

    public const string UnexpectedType = RfcBase + UnexpectedSection;

    public IResult Map(Exception? error, HttpContext http)
    {
        if (!TryReadCode(error, out var code, out var category))
        {
            logger.LogWarning(
                error,
                "Failed result without a valid error code or category ({ErrorType}); mapped to 500",
                error?.GetType().Name ?? "none");
            return Unexpected(FallbackErrorCode, http);
        }

        return category switch
        {
            "validation" => Validation(error!, code, http),
            "business" => Problem(StatusCodes.Status422UnprocessableEntity, "The request violates a business rule.", "15.5.21", error!.Message, code, http),
            "not_found" => Problem(StatusCodes.Status404NotFound, "The resource was not found.", "15.5.5", error!.Message, code, http),
            "conflict" => Problem(StatusCodes.Status409Conflict, "The request conflicts with the current state.", "15.5.10", error!.Message, code, http, error.Data[ExistingServiceIdDataKey] as Guid?),
            "unauthorized" => Unauthorized(error!, code, http),
            "rate_limited" => RateLimited(error!, code, http),
            _ => LoggedUnexpected(error!, code, http),
        };
    }

    private static bool TryReadCode(Exception? error, out string code, out string category)
    {
        code = string.Empty;
        category = string.Empty;

        if (error?.Data[CodeDataKey] is not string candidate)
        {
            return false;
        }

        var match = CodeRegex().Match(candidate);
        if (!match.Success)
        {
            return false;
        }

        code = candidate;
        category = match.Groups["category"].Value;
        return true;
    }

    private IResult Validation(Exception error, string code, HttpContext http)
    {
        var raw = error.Data[FieldErrorsDataKey];
        if (raw is not null and not Dictionary<string, string[]>)
        {
            logger.LogWarning(
                "Validation failure {ErrorCode} carries field errors of unexpected type {FieldErrorsType}; returning none",
                code,
                raw.GetType().Name);
        }

        var fieldErrors = raw is Dictionary<string, string[]> source
            ? new Dictionary<string, string[]>(source)
            : new Dictionary<string, string[]>();

        metrics.FailedResult(StatusCodes.Status400BadRequest, code);

        return TypedResults.ValidationProblem(
            fieldErrors,
            detail: error.Message,
            instance: http.Request.Path,
            title: "One or more validation errors occurred.",
            type: RfcBase + "15.5.1",
            extensions: Extensions(code, http));
    }

    private IResult Unauthorized(Exception error, string code, HttpContext http)
    {
        var problem = Problem(StatusCodes.Status401Unauthorized, "Authentication failed.", "15.5.2", error.Message, code, http);
        return http.GetEndpoint()?.Metadata.GetMetadata<SignedRequestMetadata>() is null
            ? new BearerChallengeResult(problem)
            : problem;
    }

    private IResult RateLimited(Exception error, string code, HttpContext http)
    {
        var problem = ProblemOfType(StatusCodes.Status429TooManyRequests, RequestLimits.Title, RequestLimits.ProblemType, error.Message, code, http);
        return error.Data[RetryAfterDataKey] is TimeSpan retryAfter
            ? new RetryAfterResult(problem, retryAfter)
            : problem;
    }

    private IResult LoggedUnexpected(Exception error, string code, HttpContext http)
    {
        logger.LogError(error, "Unexpected failure {ErrorCode}; mapped to 500", code);
        return Unexpected(code, http);
    }

    private IResult Unexpected(string code, HttpContext http) =>
        Problem(StatusCodes.Status500InternalServerError, UnexpectedTitle, UnexpectedSection, UnexpectedDetail, code, http);

    private IResult Problem(int status, string title, string section, string detail, string code, HttpContext http, Guid? existingServiceId = null) =>
        ProblemOfType(status, title, RfcBase + section, detail, code, http, existingServiceId);

    private IResult ProblemOfType(int status, string title, string type, string detail, string code, HttpContext http, Guid? existingServiceId = null)
    {
        metrics.FailedResult(status, code);

        var extensions = Extensions(code, http);
        if (existingServiceId is { } existingId)
        {
            extensions["existingServiceId"] = existingId;
        }

        return TypedResults.Problem(new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = type,
            Detail = detail,
            Instance = http.Request.Path,
            Extensions = extensions,
        });
    }

    private static Dictionary<string, object?> Extensions(string code, HttpContext http) => new()
    {
        ["code"] = code,
        ["traceId"] = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier,
    };

    [GeneratedRegex(@"^(booking|catalog|payments|notifications|identity)\.(?<category>validation|business|not_found|conflict|unauthorized|rate_limited|unexpected)\.[a-z][a-z0-9_]{0,63}$")]
    private static partial Regex CodeRegex();
}

internal sealed class SignedRequestMetadata;

internal sealed class BearerChallengeResult(IResult inner) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.Headers.WWWAuthenticate = "Bearer";
        return inner.ExecuteAsync(httpContext);
    }
}

internal sealed class RetryAfterResult(IResult inner, TimeSpan retryAfter) : IResult
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        httpContext.Response.Headers.RetryAfter = RequestLimits.RetryAfterSeconds(retryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return inner.ExecuteAsync(httpContext);
    }
}
