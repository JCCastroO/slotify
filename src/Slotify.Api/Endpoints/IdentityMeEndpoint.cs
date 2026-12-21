using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Identity.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class IdentityMeEndpoint
{
    public static IEndpointRouteBuilder MapIdentityMe(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/identity/me", async (ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                currentUser.Id is { } id
                    ? (await sender.Send(new GetCurrentUser(id), cancellationToken))
                        .ToHttpResult(http, profile => TypedResults.Ok(new MeResponse(profile.Id, profile.Email, profile.Roles)))
                    : TypedResults.Unauthorized())
            .WithName("IdentityMe")
            .RequireAuthorization(AuthorizationPolicies.Authenticated)
            .Produces<MeResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record MeResponse(Guid Id, string Email, IReadOnlyCollection<string> Roles)
    {
        public override string ToString() => nameof(MeResponse);
    }
}
