using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record AddedService(Guid Id, Guid BusinessId, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive);

public sealed record AddService(Guid OwnerId, Guid BusinessId, string? Name, int DurationMinutes, int PriceInCents)
    : IRequest<Result<AddedService>>
{
    public override string ToString() => $"{nameof(AddService)} {{ OwnerId = {OwnerId}, BusinessId = {BusinessId} }}";
}

internal sealed class AddServiceHandler(
    IBusinessRepository businesses,
    IServiceRepository services,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<AddServiceHandler> logger) : IRequestHandler<AddService, Result<AddedService>>
{
    public async Task<Result<AddedService>> Handle(AddService request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => AddAsync(request, ct),
            VerifyAddedAsync,
            cancellationToken);

        Record(request, result);
        if (result.IsSuccess)
        {
            return result;
        }

        var error = await ServiceNameConflict.EnrichAsync(services, request.BusinessId, request.Name, result.Exception!, cancellationToken);
        return ReferenceEquals(error, result.Exception) ? result : Result.Error<AddedService>(error);
    }

    private async Task<bool> VerifyAddedAsync(AddedService added, CancellationToken cancellationToken) =>
        await services.GetByIdAsync(added.Id, cancellationToken) is not null;

    private async Task<Result<AddedService>> AddAsync(AddService request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return Result.Error<AddedService>(CatalogErrors.BusinessNotFound);
        }

        var created = Service.Create(business.Id, request.Name, request.DurationMinutes, request.PriceInCents);
        if (!created.TryGetValue(out var service))
        {
            return Result.Error<AddedService>(created.Exception!);
        }

        if (await services.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Service.MaxPerBusiness)
        {
            return Result.Error<AddedService>(CatalogErrors.ServiceLimitReached);
        }

        services.Add(service);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<AddedService>(saved.Exception!);
        }

        return Result.Success(new AddedService(
            service.Id,
            service.BusinessId,
            service.Name.Value,
            service.Duration.Minutes,
            service.Price.InCents,
            service.Price.Currency,
            service.IsActive));
    }

    private void Record(AddService request, Result<AddedService> result)
    {
        if (result.TryGetValue(out var added))
        {
            metrics.ServiceAdded(ServiceAddOutcome.Success);
            logger.LogInformation("Service {ServiceId} added to business {BusinessId}", added.Id, added.BusinessId);
            return;
        }

        var error = result.Exception;
        if (ReferenceEquals(error, CatalogErrors.BusinessNotFound))
        {
            metrics.ServiceAdded(ServiceAddOutcome.NotFound);
            logger.LogInformation("Service not added: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
        }
        else if (error is CatalogException { Category: "validation" })
        {
            metrics.ServiceAdded(ServiceAddOutcome.Invalid);
            logger.LogInformation("Service not added to business {BusinessId}: invalid fields", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ServiceLimitReached))
        {
            metrics.ServiceAdded(ServiceAddOutcome.LimitReached);
            logger.LogInformation("Service not added to business {BusinessId}: limit reached", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ServiceNameTaken))
        {
            metrics.ServiceAdded(ServiceAddOutcome.Duplicate);
            logger.LogInformation("Service not added to business {BusinessId}: name already taken", request.BusinessId);
        }
    }
}
