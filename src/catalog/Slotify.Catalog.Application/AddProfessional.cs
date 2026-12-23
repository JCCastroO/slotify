using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Application;

public sealed record AddedProfessional(Guid Id, Guid BusinessId, string Name, bool IsActive);

public sealed record AddProfessional(Guid OwnerId, Guid BusinessId, string? Name)
    : IRequest<Result<AddedProfessional>>
{
    public override string ToString() => $"{nameof(AddProfessional)} {{ OwnerId = {OwnerId}, BusinessId = {BusinessId} }}";
}

internal sealed class AddProfessionalHandler(
    IBusinessRepository businesses,
    IProfessionalRepository professionals,
    ICatalogUnitOfWork unitOfWork,
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<AddProfessionalHandler> logger) : IRequestHandler<AddProfessional, Result<AddedProfessional>>
{
    public async Task<Result<AddedProfessional>> Handle(AddProfessional request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => AddAsync(request, ct),
            VerifyAddedAsync,
            cancellationToken);

        Record(request, result);
        return result;
    }

    private async Task<bool> VerifyAddedAsync(AddedProfessional added, CancellationToken cancellationToken) =>
        await professionals.GetByIdAsync(added.Id, cancellationToken) is not null;

    private async Task<Result<AddedProfessional>> AddAsync(AddProfessional request, CancellationToken cancellationToken)
    {
        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            return Result.Error<AddedProfessional>(CatalogErrors.BusinessNotFound);
        }

        var registered = Professional.Register(business.Id, request.Name);
        if (!registered.TryGetValue(out var professional))
        {
            return Result.Error<AddedProfessional>(registered.Exception!);
        }

        if (await professionals.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Professional.MaxPerBusiness)
        {
            return Result.Error<AddedProfessional>(CatalogErrors.ProfessionalLimitReached);
        }

        professionals.Add(professional);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<AddedProfessional>(saved.Exception!);
        }

        return Result.Success(new AddedProfessional(professional.Id, professional.BusinessId, professional.Name.Value, professional.IsActive));
    }

    private void Record(AddProfessional request, Result<AddedProfessional> result)
    {
        if (result.TryGetValue(out var added))
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.Success);
            logger.LogInformation("Professional {ProfessionalId} added to business {BusinessId}", added.Id, added.BusinessId);
            return;
        }

        var error = result.Exception;
        if (ReferenceEquals(error, CatalogErrors.BusinessNotFound))
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.NotFound);
            logger.LogInformation("Professional not added: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
        }
        else if (error is CatalogException { Category: "validation" })
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.Invalid);
            logger.LogInformation("Professional not added to business {BusinessId}: invalid fields", request.BusinessId);
        }
        else if (ReferenceEquals(error, CatalogErrors.ProfessionalLimitReached))
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.LimitReached);
            logger.LogInformation("Professional not added to business {BusinessId}: limit reached", request.BusinessId);
        }
    }
}
