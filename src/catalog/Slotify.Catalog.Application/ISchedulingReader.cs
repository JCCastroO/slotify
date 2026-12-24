using Slotify.Catalog.Contracts;

namespace Slotify.Catalog.Application;

public interface ISchedulingReader
{
    Task<SchedulingReadResult> ReadAsync(SchedulingQuery query, CancellationToken cancellationToken);
}
