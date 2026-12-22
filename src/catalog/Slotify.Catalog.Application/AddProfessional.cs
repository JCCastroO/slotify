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
        await using var transaction = await transactions.BeginAsync(cancellationToken);

        var business = await businesses.GetOwnedForUpdateAsync(request.BusinessId, request.OwnerId, cancellationToken);
        if (business is null)
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.NotFound);
            logger.LogInformation("Professional not added: business {BusinessId} not found for owner {OwnerId}", request.BusinessId, request.OwnerId);
            return Result.Error<AddedProfessional>(CatalogErrors.BusinessNotFound);
        }

        var registered = Professional.Register(business.Id, request.Name);
        if (!registered.TryGetValue(out var professional))
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.Invalid);
            logger.LogInformation("Professional not added to business {BusinessId}: invalid fields", business.Id);
            return Result.Error<AddedProfessional>(registered.Exception!);
        }

        if (await professionals.CountActiveByBusinessAsync(business.Id, cancellationToken) >= Professional.MaxPerBusiness)
        {
            metrics.ProfessionalAdded(ProfessionalAddOutcome.LimitReached);
            logger.LogInformation("Professional not added to business {BusinessId}: limit reached", business.Id);
            return Result.Error<AddedProfessional>(CatalogErrors.ProfessionalLimitReached);
        }

        professionals.Add(professional);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<AddedProfessional>(saved.Exception!);
        }

        await transaction.CommitAsync(cancellationToken);

        metrics.ProfessionalAdded(ProfessionalAddOutcome.Success);
        logger.LogInformation("Professional {ProfessionalId} added to business {BusinessId}", professional.Id, business.Id);
        return Result.Success(new AddedProfessional(professional.Id, professional.BusinessId, professional.Name.Value, professional.IsActive));
    }
}
