namespace Slotify.Catalog.Domain;

public interface IWeeklyScheduleRepository
{
    Task ReplaceAsync(WeeklySchedule schedule, CancellationToken cancellationToken);
}
