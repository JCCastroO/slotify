using MediatR;
using Slotify.Api.Networking;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogRegisterBusinessEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapCatalogRegisterBusiness(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/catalog/businesses", async ([FromBody] RegisterBusinessRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                return (await sender.Send(new RegisterBusiness(ownerId, request?.Name, request?.TimeZone), cancellationToken))
                    .ToHttpResult(http, business => TypedResults.Created(
                        $"/v1/catalog/businesses/{business.Id}",
                        new RegisterBusinessResponse(business.Id, business.Name, business.TimeZone)));
            })
            .WithName("CatalogRegisterBusiness")
            .WithSummary("Registers a business owned by the signed-in user.")
            .WithDescription("The owner comes only from the access token; any ownerId in the body is ignored. The owner role is read from the access token, so a user who just added the owner role through PUT /v1/identity/me/roles/owner must sign in again before calling this endpoint. The name is trimmed and unique per owner, ignoring case. The time zone must be an IANA id such as America/Sao_Paulo.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<RegisterBusinessRequest>("application/json")
            .Produces<RegisterBusinessResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record RegisterBusinessRequest(string? Name, string? TimeZone)
    {
        public override string ToString() => nameof(RegisterBusinessRequest);
    }

    internal sealed record RegisterBusinessResponse(Guid Id, string Name, string TimeZone)
    {
        public override string ToString() => nameof(RegisterBusinessResponse);
    }
}
