using System.Diagnostics.Metrics;

namespace Slotify.Api.Errors;

internal sealed class ApiMetrics
{
    public const string MeterName = "Slotify.Api";

    public const string FailedResultsName = "slotify.api.failed_results";

    private readonly Counter<long> failedResults;

    public ApiMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        failedResults = meter.CreateCounter<long>(FailedResultsName, unit: "{result}", description: "Failed results mapped to ProblemDetails");
    }

    public void FailedResult(int statusCode, string errorCode) =>
        failedResults.Add(1, new KeyValuePair<string, object?>("status_code", statusCode), new KeyValuePair<string, object?>("error_code", errorCode));
}
