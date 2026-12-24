namespace Slotify.Catalog.Contracts;

public interface ISchedulingReadContract
{
    Task<SchedulingReadResult> GetSchedulingDataAsync(SchedulingQuery query, CancellationToken cancellationToken);
}
