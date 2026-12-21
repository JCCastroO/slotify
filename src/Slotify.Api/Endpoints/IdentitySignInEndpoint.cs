using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.RateLimiting;
using Slotify.Identity.Application;

namespace Slotify.Api.Endpoints;

internal static class IdentitySignInEndpoint
{
    public static IEndpointRouteBuilder MapIdentitySignIn(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/identity/sign-in", async ([FromBody] SignInRequest? request, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                (await sender.Send(new SignIn(request?.Email, request?.Password, ClientKey.From(http)), cancellationToken))
                    .ToHttpResult(http, signedIn => TypedResults.Ok(new SignInResponse(signedIn.Token.Value, "Bearer", signedIn.Token.ExpiresAt))))
            .WithName("IdentitySignIn")
            .WithDescription(
                "Returns a bearer token for a correct email and password. "
                + "Answers 429 with Retry-After in two cases: the client sent too many requests to this route (code rate_limited), "
                + "or the same email failed to sign in too many times from the same client (5 times within 15 minutes by default; code identity.rate_limited.sign_in_blocked). "
                + "A blocked attempt is refused even with the correct password, and the same response is given whether or not the account exists.")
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
