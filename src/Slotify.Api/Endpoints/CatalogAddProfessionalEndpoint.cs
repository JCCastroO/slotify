using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogAddProfessionalEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapCatalogAddProfessional(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/catalog/businesses/{businessId}/professionals", async (string businessId, [FromBody] AddProfessionalRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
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

                var command = new AddProfessional(ownerId, parsedBusinessId, request?.Name);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, professional => TypedResults.Created(
                        $"/v1/catalog/businesses/{professional.BusinessId}/professionals/{professional.Id}",
                        new AddProfessionalResponse(professional.Id, professional.BusinessId, professional.Name, professional.IsActive)));
            })
            .WithName("CatalogAddProfessional")
            .WithSummary("Adds a professional to a business owned by the signed-in user.")
            .WithDescription("The owner comes only from the access token; any userId or ownerId in the body is ignored, and the professional is not linked to a user. Returns 404 catalog.not_found.business both when the business does not exist and when it belongs to another owner. The name is trimmed and not unique: two professionals may share a name. A business holds at most 50 professionals (409 catalog.conflict.professional_limit_reached). The Location header points to the by-id read of the professional.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<AddProfessionalRequest>("application/json")
            .Produces<AddProfessionalResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record AddProfessionalRequest(string? Name)
    {
        public override string ToString() => nameof(AddProfessionalRequest);
    }

    internal sealed record AddProfessionalResponse(Guid Id, Guid BusinessId, string Name, bool IsActive)
    {
        public override string ToString() => nameof(AddProfessionalResponse);
    }
}
