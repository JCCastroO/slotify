using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogEditProfessionalEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapCatalogEditProfessional(this IEndpointRouteBuilder app)
    {
        app.MapPut("/v1/catalog/businesses/{businessId}/professionals/{professionalId}", async (string businessId, string professionalId, [FromBody] EditProfessionalRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                var parsedProfessionalId = ParseId(professionalId, "professional");
                var command = new EditProfessional(ownerId, parsedBusinessId, parsedProfessionalId, request?.Name);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, professional => TypedResults.Ok(new EditedProfessionalResponse(
                        professional.Id, professional.BusinessId, professional.Name, professional.IsActive, professional.ServiceIds)));
            })
            .WithName("CatalogEditProfessional")
            .WithSummary("Renames a professional of a business owned by the signed-in user.")
            .WithDescription("Full-body replacement of name; isActive, userId and any unknown property in the body are ignored, and the active state never changes here. Returns the by-id representation, including isActive and serviceIds. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. An invalid name or a malformed id or body returns 400. There is no version check: the last write wins.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<EditProfessionalRequest>("application/json")
            .Produces<EditedProfessionalResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record EditProfessionalRequest(string? Name)
    {
        public override string ToString() => nameof(EditProfessionalRequest);
    }

    internal sealed record EditedProfessionalResponse(Guid Id, Guid BusinessId, string Name, bool IsActive, IReadOnlyCollection<Guid> ServiceIds)
    {
        public override string ToString() => nameof(EditedProfessionalResponse);
    }
}
