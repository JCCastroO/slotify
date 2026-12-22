using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record EditedService(Guid Id, Guid BusinessId, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive);

public sealed record EditService(Guid OwnerId, Guid BusinessId, Guid ServiceId, string? Name, int DurationMinutes, int PriceInCents)
    : IRequest<Result<EditedService>>
{
    public override string ToString() =>
        $"{nameof(EditService)} {{ OwnerId = {OwnerId}, BusinessId = {BusinessId}, ServiceId = {ServiceId} }}";
}

internal sealed class EditServiceHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    CatalogMetrics metrics,
    ILogger<EditServiceHandler> logger) : IRequestHandler<EditService, Result<EditedService>>
{
    public async Task<Result<EditedService>> Handle(EditService request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetByIdAsync(request.BusinessId, cancellationToken);
        if (business is null || business.OwnerId != request.OwnerId)
        {
            return NotFound(CatalogErrors.BusinessNotFound, "business", request.BusinessId);
        }

        var service = await services.GetByIdAsync(request.ServiceId, cancellationToken);
        if (service is null || service.BusinessId != business.Id)
        {
            return NotFound(CatalogErrors.ServiceNotFound, "service", request.ServiceId);
        }

        var updated = service.Update(request.Name, request.DurationMinutes, request.PriceInCents);
        if (!updated.IsSuccess)
        {
            metrics.ServiceEdited(ServiceEditOutcome.Invalid);
            logger.LogInformation("Service {ServiceId} not edited: invalid fields", service.Id);
            return Result.Error<EditedService>(updated.Exception!);
        }

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            if (!ReferenceEquals(saved.Exception, CatalogErrors.ServiceNameTaken))
            {
                return Result.Error<EditedService>(saved.Exception!);
            }

            metrics.ServiceEdited(ServiceEditOutcome.Duplicate);
            logger.LogInformation("Service {ServiceId} not edited: name already taken in business {BusinessId}", request.ServiceId, business.Id);
            var error = await ServiceNameConflict.EnrichAsync(services, business.Id, request.Name, saved.Exception!, cancellationToken);
            return Result.Error<EditedService>(error);
        }

        metrics.ServiceEdited(ServiceEditOutcome.Success);
        logger.LogInformation("Service {ServiceId} edited in business {BusinessId}", service.Id, business.Id);
        return Result.Success(new EditedService(
            service.Id,
            service.BusinessId,
            service.Name.Value,
            service.Duration.Minutes,
            service.Price.InCents,
            service.Price.Currency,
            service.IsActive));
    }

    private Result<EditedService> NotFound(Exception error, string resource, Guid id)
    {
        metrics.ServiceEdited(ServiceEditOutcome.NotFound);
        logger.LogInformation("Service not edited: {Resource} {ResourceId} not found", resource, id);
        return Result.Error<EditedService>(error);
    }
}
