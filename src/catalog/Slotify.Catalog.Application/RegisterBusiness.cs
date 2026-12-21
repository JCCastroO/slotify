using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record RegisteredBusiness(Guid Id, string Name, string TimeZone);

public sealed record RegisterBusiness(Guid OwnerId, string? Name, string? TimeZone) : IRequest<Result<RegisteredBusiness>>
{
    public override string ToString() => $"{nameof(RegisterBusiness)} {{ OwnerId = {OwnerId} }}";
}

internal sealed class RegisterBusinessHandler(
    IBusinessRepository businesses,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<RegisterBusinessHandler> logger) : IRequestHandler<RegisterBusiness, Result<RegisteredBusiness>>
{
    public async Task<Result<RegisteredBusiness>> Handle(RegisterBusiness request, CancellationToken cancellationToken)
    {
        var created = Business.Register(request.OwnerId, request.Name, request.TimeZone);
        if (!created.TryGetValue(out var business))
        {
            metrics.BusinessRegistered(BusinessRegistrationOutcome.Invalid);
            logger.LogInformation("Business registration rejected for owner {OwnerId}: invalid fields", request.OwnerId);
            return Result.Error<RegisteredBusiness>(created.Exception!);
        }

        businesses.Add(business);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            if (ReferenceEquals(saved.Exception, CatalogErrors.BusinessNameTaken))
            {
                metrics.BusinessRegistered(BusinessRegistrationOutcome.Duplicate);
                logger.LogInformation("Business registration rejected for owner {OwnerId}: name already taken", request.OwnerId);
            }

            return Result.Error<RegisteredBusiness>(saved.Exception!);
        }

        metrics.BusinessRegistered(BusinessRegistrationOutcome.Success);
        logger.LogInformation("Business {BusinessId} registered for owner {OwnerId}", business.Id, business.OwnerId);
        return Result.Success(new RegisteredBusiness(business.Id, business.Name.Value, business.TimeZone.Value));
    }
}
