using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogAddServiceEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapCatalogAddService(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/catalog/businesses/{businessId}/services", async (string businessId, [FromBody] AddServiceRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                if (!Guid.TryParse(businessId, out var parsedBusinessId))
                {
                    throw new BadHttpRequestException("The business id is not a valid GUID.", StatusCodes.Status400BadRequest);
                }

                var command = new AddService(ownerId, parsedBusinessId, request?.Name, request?.DurationMinutes ?? 0, request?.PriceInCents ?? -1);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, service => TypedResults.Created(
                        $"/v1/catalog/businesses/{service.BusinessId}/services/{service.Id}",
                        new AddServiceResponse(service.Id, service.BusinessId, service.Name, service.DurationMinutes, service.PriceInCents, service.Currency, service.IsActive)));
            })
            .WithName("CatalogAddService")
            .WithSummary("Adds a service to a business owned by the signed-in user.")
            .WithDescription("The owner comes only from the access token; any ownerId in the body is ignored. The response includes isActive (always true for a new service). Returns 404 catalog.not_found.business both when the business does not exist and when it belongs to another owner. The name is trimmed and unique per business, ignoring case (409 catalog.conflict.service_name_taken). The duration is in minutes, in multiples of 5. The price is an integer in cents; the currency is fixed. A business holds at most 100 services (409 catalog.conflict.service_limit_reached). The Location header points to the by-id read of the service. The 409 catalog.conflict.service_name_taken problem carries the extension member existingServiceId when the existing service with that name is inactive, so the owner can reactivate or rename it.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<AddServiceRequest>("application/json")
            .Produces<AddServiceResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record AddServiceRequest(string? Name, int? DurationMinutes, int? PriceInCents)
    {
        public override string ToString() => nameof(AddServiceRequest);
    }

    internal sealed record AddServiceResponse(Guid Id, Guid BusinessId, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive)
    {
        public override string ToString() => nameof(AddServiceResponse);
    }
}
