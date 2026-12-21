using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Identity.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class IdentityOwnRoleEndpoint
{
    public static IEndpointRouteBuilder MapIdentityOwnRole(this IEndpointRouteBuilder app)
    {
        app.MapPut("/v1/identity/me/roles/{role}", async (string role, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } id)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                return (await sender.Send(new AddOwnRole(id, role), cancellationToken))
                    .ToHttpResult(http, roles => TypedResults.Ok(new OwnRolesResponse(roles.Id, roles.Roles)));
            })
            .WithName("IdentityAddOwnRole")
            .WithSummary("Adds the owner or professional role to the signed-in user's own account.")
            .WithDescription("Idempotent. The user comes only from the access token. Roles already held, including client, return 200 with no change. The access token already issued is not updated: sign in again to get a token with the new role.")
            .RequireAuthorization(AuthorizationPolicies.Authenticated)
            .Produces<OwnRolesResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record OwnRolesResponse(Guid Id, IReadOnlyCollection<string> Roles)
    {
        public override string ToString() => nameof(OwnRolesResponse);
    }
}
