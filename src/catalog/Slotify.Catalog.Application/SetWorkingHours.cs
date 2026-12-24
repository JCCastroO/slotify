using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record SetWorkingHours(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, IReadOnlyList<DayInput>? Days)
    : IRequest<Result>;

internal sealed class SetWorkingHoursHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IWeeklyScheduleRepository schedules,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<SetWorkingHoursHandler> logger) : IRequestHandler<SetWorkingHours, Result>
{
    public async Task<Result> Handle(SetWorkingHours request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => ReplaceAsync(request, ct),
            verifySucceeded: null,
            cancellationToken);

        Record(request, result);
        return result.IsSuccess ? Result.Success() : Result.Error(result.Exception!);
    }

    private async Task<Result<int>> ReplaceAsync(SetWorkingHours request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return Result.Error<int>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetForUpdateAsync(business.Id, request.ProfessionalId, cancellationToken);
        if (professional is null)
        {
            return Result.Error<int>(CatalogErrors.ProfessionalNotFound);
        }

        var schedule = new WeeklySchedule(business.Id, professional.Id);
        var replaced = schedule.Replace(request.Days);
        if (!replaced.IsSuccess)
        {
            return Result.Error<int>(replaced.Exception!);
        }

        await schedules.ReplaceAsync(schedule, cancellationToken);
        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsSuccess ? Result.Success(schedule.Intervals.Count) : Result.Error<int>(saved.Exception!);
    }

    private void Record(SetWorkingHours request, Result<int> result)
    {
        if (result.TryGetValue(out var count))
        {
            metrics.WorkingHoursSet(WorkingHoursSetOutcome.Success);
            logger.LogInformation(
                "Working hours of professional {ProfessionalId} replaced with {IntervalCount} intervals",
                request.ProfessionalId,
                count);
            return;
        }

        var error = result.Exception;
        if (ReferenceEquals(error, CatalogErrors.BusinessNotFound))
        {
            NotFound("business", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ProfessionalNotFound))
        {
            NotFound("professional", request.ProfessionalId);
        }
        else if (error is CatalogException { Code: "catalog.validation.invalid_interval" or "catalog.validation.intervals_overlap" })
        {
            metrics.WorkingHoursSet(WorkingHoursSetOutcome.Invalid);
            logger.LogInformation("Working hours of professional {ProfessionalId} not set: invalid intervals", request.ProfessionalId);
        }
    }

    private void NotFound(string resource, Guid id)
    {
        metrics.WorkingHoursSet(WorkingHoursSetOutcome.NotFound);
        logger.LogInformation("Working hours not set: {Resource} {ResourceId} not found", resource, id);
    }
}
