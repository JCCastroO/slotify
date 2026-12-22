using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogProfessionalStatusEndpoint
{
    public static IEndpointRouteBuilder MapCatalogProfessionalStatus(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/deactivate", (string businessId, string professionalId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                ChangeAsync(businessId, professionalId, currentUser, sender, http, (owner, business, professional) => new DeactivateProfessional(owner, business, professional), cancellationToken))
            .WithName("CatalogDeactivateProfessional")
            .WithSummary("Deactivates a professional of a business owned by the signed-in user.")
            .WithDescription("Idempotent: deactivating a professional that is already inactive returns 204 with no effect. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapPost("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/reactivate", (string businessId, string professionalId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                ChangeAsync(businessId, professionalId, currentUser, sender, http, (owner, business, professional) => new ReactivateProfessional(owner, business, professional), cancellationToken))
            .WithName("CatalogReactivateProfessional")
            .WithSummary("Reactivates a professional of a business owned by the signed-in user.")
            .WithDescription("Idempotent: reactivating a professional that is already active returns 204 with no effect. Returns 409 catalog.conflict.professional_limit_reached when the business already holds 50 active professionals. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static async Task<IResult> ChangeAsync(
        string businessId,
        string professionalId,
        ICurrentUser currentUser,
        ISender sender,
        HttpContext http,
        Func<Guid, Guid, Guid, IRequest<OperationResult.Result>> createCommand,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } ownerId)
        {
            await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
            return Results.Empty;
        }

        var command = createCommand(ownerId, ParseId(businessId, "business"), ParseId(professionalId, "professional"));
        var result = await sender.Send(command, cancellationToken);
        return result.IsSuccess
            ? TypedResults.NoContent()
            : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
    }

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);
}
