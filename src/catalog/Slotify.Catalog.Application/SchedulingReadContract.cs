using Slotify.Catalog.Contracts;

namespace Slotify.Catalog.Application;

internal sealed class SchedulingReadContract(ISchedulingReader reader, CatalogMetrics metrics) : ISchedulingReadContract
{
    public async Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var result = IsValidRange(query)
            ? await reader.ReadAsync(query, cancellationToken)
            : SchedulingReadResult.Failed(SchedulingReadStatus.InvalidRange);
        metrics.SchedulingDataRead(result.Status);
        return result;
    }

    private static bool IsValidRange(SchedulingQuery query) =>
        query.To >= query.From && query.To.DayNumber - query.From.DayNumber <= SchedulingQuery.MaxRangeDays;
}
