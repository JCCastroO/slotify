using System.Diagnostics.Metrics;

namespace Slotify.Api.Errors;

internal sealed class ApiMetrics
{
    public const string MeterName = "Slotify.Api";

    public const string FailedResultsName = "slotify.api.failed_results";

    public const string RateLimitedName = "slotify.api.rate_limited_requests";

    public const string ReadinessFailuresName = "slotify.api.readiness_failures";

    private readonly Counter<long> readinessFailures;

    private readonly Counter<long> failedResults;

    private readonly Counter<long> rateLimited;

    public ApiMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        failedResults = meter.CreateCounter<long>(FailedResultsName, unit: "{result}", description: "Failed results mapped to ProblemDetails");
        rateLimited = meter.CreateCounter<long>(RateLimitedName, unit: "{request}", description: "Requests rejected by the request limit");
        readinessFailures = meter.CreateCounter<long>(ReadinessFailuresName, unit: "{failure}", description: "Readiness probes answered with 503 because the database is not ready");
    }

    public void ReadinessFailed() => readinessFailures.Add(1);

    public void FailedResult(int statusCode, string errorCode) =>
        failedResults.Add(1, new KeyValuePair<string, object?>("status_code", statusCode), new KeyValuePair<string, object?>("error_code", errorCode));

    public void RateLimited(string route) =>
        rateLimited.Add(1, new KeyValuePair<string, object?>("route", route));
}
