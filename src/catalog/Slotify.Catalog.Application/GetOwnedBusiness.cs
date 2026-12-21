using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record BusinessDetails(Guid Id, string Name, string TimeZone);

public sealed record GetOwnedBusiness(Guid OwnerId, Guid BusinessId) : IRequest<Result<BusinessDetails>>;

internal sealed class GetOwnedBusinessHandler(
    IBusinessRepository businesses,
    CatalogMetrics metrics,
    ILogger<GetOwnedBusinessHandler> logger) : IRequestHandler<GetOwnedBusiness, Result<BusinessDetails>>
{
    public async Task<Result<BusinessDetails>> Handle(GetOwnedBusiness request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            metrics.BusinessRead(BusinessReadOutcome.NotFound);
            logger.LogInformation("Business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<BusinessDetails>(CatalogErrors.BusinessNotFound);
        }

        metrics.BusinessRead(BusinessReadOutcome.Found);
        logger.LogInformation("Business {BusinessId} read by owner {OwnerId}", business.Id, request.OwnerId);
        return Result.Success(new BusinessDetails(business.Id, business.Name.Value, business.TimeZone.Value));
    }
}
