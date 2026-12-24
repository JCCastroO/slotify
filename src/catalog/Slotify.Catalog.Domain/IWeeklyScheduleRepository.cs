namespace Slotify.Catalog.Domain;

public interface IWeeklyScheduleRepository
{
    Task<WeeklySchedule> GetAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken);

    Task ReplaceAsync(WeeklySchedule schedule, CancellationToken cancellationToken);
}
