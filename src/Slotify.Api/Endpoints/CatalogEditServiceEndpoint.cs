using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogEditServiceEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapCatalogEditService(this IEndpointRouteBuilder app)
    {
        app.MapPut("/v1/catalog/businesses/{businessId}/services/{serviceId}", async (string businessId, string serviceId, [FromBody] EditServiceRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                var parsedServiceId = ParseId(serviceId, "service");
                var command = new EditService(ownerId, parsedBusinessId, parsedServiceId, request?.Name, request?.DurationMinutes ?? 0, request?.PriceInCents ?? -1);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, service => TypedResults.Ok(new CatalogReadServicesEndpoint.ServiceResponse(
                        service.Id, service.BusinessId, service.Name, service.DurationMinutes, service.PriceInCents, service.Currency, service.IsActive)));
            })
            .WithName("CatalogEditService")
            .WithSummary("Edits the name, duration and price of a service of a business owned by the signed-in user.")
            .WithDescription("Full-body replacement of name, durationMinutes and priceInCents; isActive and any unknown property in the body are ignored, and the active state never changes here. Returns the by-id representation, including isActive. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.service when the service does not exist or belongs to another business. The name is trimmed and unique per business, ignoring case (409 catalog.conflict.service_name_taken); when the existing service with that name is inactive, the problem carries the extension member existingServiceId so the owner can reactivate or rename it. A malformed id or body returns 400. There is no version check: the last write wins.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<EditServiceRequest>("application/json")
            .Produces<CatalogReadServicesEndpoint.ServiceResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record EditServiceRequest(string? Name, int? DurationMinutes, int? PriceInCents)
    {
        public override string ToString() => nameof(EditServiceRequest);
    }
}
