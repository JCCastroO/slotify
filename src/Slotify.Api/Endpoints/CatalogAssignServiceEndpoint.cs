using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogAssignServiceEndpoint
{
    public static IEndpointRouteBuilder MapCatalogAssignService(this IEndpointRouteBuilder app)
    {
        app.MapPut("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/services/{serviceId}", async (string businessId, string professionalId, string serviceId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var command = new AssignService(
                    ownerId,
                    ParseId(businessId, "business"),
                    ParseId(professionalId, "professional"),
                    ParseId(serviceId, "service"));
                var result = await sender.Send(command, cancellationToken);
                return result.IsSuccess
                    ? TypedResults.NoContent()
                    : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
            })
            .WithName("CatalogAssignService")
            .WithSummary("Assigns a service to a professional of a business owned by the signed-in user.")
            .WithDescription("Idempotent: assigning a service that is already assigned returns 204 with no effect, also for simultaneous identical requests. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, 404 catalog.not_found.professional when the professional is not in the business, and 404 catalog.not_found.service when the service does not exist or belongs to another business. A new assignment is rejected with 409 catalog.conflict.service_inactive when the service is inactive, then with 409 catalog.conflict.professional_inactive when the professional is inactive; repeating an existing assignment still returns 204 even if either side is inactive. A malformed id returns 400.")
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

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);
}
