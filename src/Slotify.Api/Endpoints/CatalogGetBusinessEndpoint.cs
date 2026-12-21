using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogGetBusinessEndpoint
{
    public static IEndpointRouteBuilder MapCatalogGetBusiness(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{id}", async (string id, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                if (!Guid.TryParse(id, out var businessId))
                {
                    throw new BadHttpRequestException("The business id is not a valid GUID.", StatusCodes.Status400BadRequest);
                }

                return (await sender.Send(new GetOwnedBusiness(ownerId, businessId), cancellationToken))
                    .ToHttpResult(http, business => TypedResults.Ok(new BusinessResponse(business.Id, business.Name, business.TimeZone)));
            })
            .WithName("CatalogGetBusiness")
            .WithSummary("Reads a business owned by the signed-in user.")
            .WithDescription("Returns 404 catalog.not_found.business both when the id does not exist and when the business belongs to another owner, so existence is not revealed. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<BusinessResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record BusinessResponse(Guid Id, string Name, string TimeZone)
    {
        public override string ToString() => nameof(BusinessResponse);
    }
}
