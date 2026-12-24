using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogRemoveDayOffEndpoint
{
    public const string OperationId = "CatalogRemoveDayOff";

    public static IEndpointRouteBuilder MapCatalogRemoveDayOff(this IEndpointRouteBuilder app)
    {
        app.MapDelete("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/days-off/{dayOffId}", async (string businessId, string professionalId, string dayOffId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var command = new RemoveDayOff(
                    ownerId,
                    ParseId(businessId, "business"),
                    ParseId(professionalId, "professional"),
                    ParseId(dayOffId, "day off"));
                var result = await sender.Send(command, cancellationToken);
                return result.IsSuccess
                    ? TypedResults.NoContent()
                    : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
            })
            .WithName(OperationId)
            .WithSummary("Removes a day off of a professional of a business owned by the signed-in user.")
            .WithDescription("Returns 204 with no body. The day off is deleted for good, and bookings are never cancelled or changed. Not idempotent: a repeated delete returns 404 catalog.not_found.day_off, and so does a day off that belongs to another professional or business. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400 bad_request. Allowed for an inactive professional.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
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
}
