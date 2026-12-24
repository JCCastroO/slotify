using Microsoft.EntityFrameworkCore;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Infrastructure.Persistence;

internal sealed class WeeklyScheduleRepository(CatalogDbContext context) : IWeeklyScheduleRepository
{
    public async Task<WeeklySchedule> GetAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken)
    {
        var intervals = await context.WorkingIntervals
            .AsNoTracking()
            .Where(interval => interval.BusinessId == businessId && interval.ProfessionalId == professionalId)
            .ToListAsync(cancellationToken);
        return new WeeklySchedule(businessId, professionalId, intervals);
    }

    public async Task ReplaceAsync(WeeklySchedule schedule, CancellationToken cancellationToken)
    {
        await context.WorkingIntervals
            .Where(interval => interval.BusinessId == schedule.BusinessId && interval.ProfessionalId == schedule.ProfessionalId)
            .ExecuteDeleteAsync(cancellationToken);
        context.WorkingIntervals.AddRange(schedule.Intervals);
    }
}
