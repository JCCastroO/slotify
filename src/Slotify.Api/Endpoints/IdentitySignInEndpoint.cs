using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.RateLimiting;
using Slotify.Identity.Application;

namespace Slotify.Api.Endpoints;

internal static class IdentitySignInEndpoint
{
    public static IEndpointRouteBuilder MapIdentitySignIn(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/identity/sign-in", async ([FromBody] SignInRequest? request, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                (await sender.Send(new SignIn(request?.Email, request?.Password), cancellationToken))
                    .ToHttpResult(http, signedIn => TypedResults.Ok(new SignInResponse(signedIn.Token.Value, "Bearer", signedIn.Token.ExpiresAt))))
            .WithName("IdentitySignIn")
            .AllowAnonymous()
            .RequireRateLimiting(RequestLimits.SignInPolicy)
            .Produces<SignInResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record SignInRequest(string? Email, string? Password)
    {
        public override string ToString() => nameof(SignInRequest);
    }

    internal sealed record SignInResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt)
    {
        public override string ToString() => nameof(SignInResponse);
    }
}
