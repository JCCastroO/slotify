using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Identity.Contracts;
using Slotify.Payments.Application;

namespace Slotify.Api.Endpoints;

internal static class PaymentsDepositEndpoint
{
    public static IEndpointRouteBuilder MapPaymentsDeposit(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/payments/bookings/{bookingId}/deposit", async (string bookingId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } clientId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                return (await sender.Send(new RequestDeposit(bookingId, clientId), cancellationToken))
                    .ToHttpResult(http, deposit => TypedResults.Ok(DepositResponse.From(deposit)));
            })
            .WithName("PaymentsDeposit")
            .WithSummary("Requests the Pix deposit of a pending booking, for its client.")
            .WithDescription("Takes no body. Returns 200 with the txid, the deposit amountInCents (30% of the price, rounded up to the cent), the simulated pixCode and the expiresAt of the booking (UTC). Repeating the request for a pending booking returns the same charge with the same txid and pixCode, and concurrent requests create a single charge. Errors: 404 payments.not_found.booking when the booking does not exist or belongs to another client, so existence is not revealed; 409 payments.conflict.booking_not_active when the booking is confirmed, cancelled or expired; 400 payments.validation.invalid_request when the id is not a valid GUID; 401 without a valid token; 403 without the client role.")
            .RequireAuthorization(AuthorizationPolicies.Client)
            .Produces<DepositResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record DepositResponse(string Txid, int AmountInCents, string PixCode, DateTimeOffset ExpiresAt)
    {
        public static DepositResponse From(DepositDetails deposit) =>
            new(deposit.Txid, deposit.AmountInCents, deposit.PixCode, deposit.ExpiresAt);

        public override string ToString() => nameof(DepositResponse);
    }
}
