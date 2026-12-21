using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.RateLimiting;
using Slotify.Identity.Application;

namespace Slotify.Api.Endpoints;

internal static class IdentityRegisterEndpoint
{
    public static IEndpointRouteBuilder MapIdentityRegister(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/identity/register", async ([FromBody] RegisterRequest? request, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                (await sender.Send(new RegisterUser(request?.Email, request?.Password), cancellationToken))
                    .ToHttpResult(http, user => TypedResults.Json(new RegisterResponse(user.Id, user.Roles), statusCode: StatusCodes.Status201Created)))
            .WithName("IdentityRegister")
            .AllowAnonymous()
            .RequireRateLimiting(RequestLimits.RegisterPolicy)
            .Produces<RegisterResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record RegisterRequest(string? Email, string? Password);

    internal sealed record RegisterResponse(Guid Id, IReadOnlyList<string> Roles);
}
