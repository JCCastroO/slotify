using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record GetWorkingHours(Guid OwnerId, Guid BusinessId, Guid ProfessionalId) : IRequest<Result<WeeklySchedule>>;

internal sealed class GetWorkingHoursHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IWeeklyScheduleRepository schedules,
    CatalogMetrics metrics,
    ILogger<GetWorkingHoursHandler> logger) : IRequestHandler<GetWorkingHours, Result<WeeklySchedule>>
{
    public async Task<Result<WeeklySchedule>> Handle(GetWorkingHours request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.WorkingHoursRead(ReadOutcome.NotFound);
            logger.LogInformation("Working hours not read: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<WeeklySchedule>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            metrics.WorkingHoursRead(ReadOutcome.NotFound);
            logger.LogInformation("Working hours not read: professional {ProfessionalId} not found in business {BusinessId}", request.ProfessionalId, business.Id);
            return Result.Error<WeeklySchedule>(CatalogErrors.ProfessionalNotFound);
        }

        var schedule = await schedules.GetAsync(business.Id, professional.Id, cancellationToken);
        metrics.WorkingHoursRead(ReadOutcome.Found);
        logger.LogInformation("Working hours of professional {ProfessionalId} read with {IntervalCount} intervals", professional.Id, schedule.Intervals.Count);
        return Result.Success(schedule);
    }
}
