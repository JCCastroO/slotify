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
    ICatalogTransactions transactions,
    CatalogMetrics metrics,
    ILogger<RegisterBusinessHandler> logger) : IRequestHandler<RegisterBusiness, Result<RegisteredBusiness>>
{
    public async Task<Result<RegisteredBusiness>> Handle(RegisterBusiness request, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync(
            ct => RegisterAsync(request, ct),
            VerifyRegisteredAsync,
            cancellationToken);

        Record(request, result);
        return result;
    }

    private async Task<bool> VerifyRegisteredAsync(RegisteredBusiness registered, CancellationToken cancellationToken) =>
        await businesses.GetByIdAsync(registered.Id, cancellationToken) is not null;

    private async Task<Result<RegisteredBusiness>> RegisterAsync(RegisterBusiness request, CancellationToken cancellationToken)
    {
        var created = Business.Register(request.OwnerId, request.Name, request.TimeZone);
        if (!created.TryGetValue(out var business))
        {
            return Result.Error<RegisteredBusiness>(created.Exception!);
        }

        businesses.Add(business);

        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<RegisteredBusiness>(saved.Exception!);
        }

        return Result.Success(new RegisteredBusiness(business.Id, business.Name.Value, business.TimeZone.Value));
    }

    private void Record(RegisterBusiness request, Result<RegisteredBusiness> result)
    {
        if (result.TryGetValue(out var registered))
        {
            metrics.BusinessRegistered(BusinessRegistrationOutcome.Success);
            logger.LogInformation("Business {BusinessId} registered for owner {OwnerId}", registered.Id, request.OwnerId);
        }
        else if (result.Exception is CatalogException { Category: "validation" })
        {
            metrics.BusinessRegistered(BusinessRegistrationOutcome.Invalid);
            logger.LogInformation("Business registration rejected for owner {OwnerId}: invalid fields", request.OwnerId);
        }
        else if (ReferenceEquals(result.Exception, CatalogErrors.BusinessNameTaken))
        {
            metrics.BusinessRegistered(BusinessRegistrationOutcome.Duplicate);
            logger.LogInformation("Business registration rejected for owner {OwnerId}: name already taken", request.OwnerId);
        }
    }
}
