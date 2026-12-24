using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record RemoveDayOff(Guid OwnerId, Guid BusinessId, Guid ProfessionalId, Guid DayOffId) : IRequest<Result>;

internal sealed class RemoveDayOffHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    IDayOffRepository daysOff,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<RemoveDayOffHandler> logger) : IRequestHandler<RemoveDayOff, Result>
{
    public async Task<Result> Handle(RemoveDayOff request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => RemoveAsync(request, ct),
            async (removedId, ct) => !await daysOff.ExistsAsync(removedId, ct),
            cancellationToken);

        if (result.IsSuccess)
        {
            metrics.DayOffRemoved(DayOffRemoveOutcome.Success);
            logger.LogInformation("Day off {DayOffId} removed from professional {ProfessionalId}", request.DayOffId, request.ProfessionalId);
            return Result.Success();
        }

        metrics.DayOffRemoved(DayOffRemoveOutcome.NotFound);
        logger.LogInformation("Day off {DayOffId} not removed: not found", request.DayOffId);
        return Result.Error(result.Exception!);
    }

    private async Task<Result<Guid>> RemoveAsync(RemoveDayOff request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return Result.Error<Guid>(CatalogErrors.BusinessNotFound);
        }

        var professional = await professionals.GetByIdAsync(request.ProfessionalId, cancellationToken);
        if (professional is null || professional.BusinessId != business.Id)
        {
            return Result.Error<Guid>(CatalogErrors.ProfessionalNotFound);
        }

        var removed = await daysOff.RemoveAsync(business.Id, professional.Id, request.DayOffId, cancellationToken);
        return removed ? Result.Success(request.DayOffId) : Result.Error<Guid>(CatalogErrors.DayOffNotFound);
    }
}
