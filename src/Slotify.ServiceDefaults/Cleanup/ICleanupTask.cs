namespace Slotify.ServiceDefaults.Cleanup;

public interface ICleanupTask
{
    string Name { get; }

    Task<int> RunAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
