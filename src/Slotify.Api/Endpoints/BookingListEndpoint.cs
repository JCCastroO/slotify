using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;
using static Slotify.Api.Endpoints.BookingGetEndpoint;

namespace Slotify.Api.Endpoints;

internal static class BookingListEndpoint
{
    public static IEndpointRouteBuilder MapBookingList(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/booking/bookings", async (string? from, string? to, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } clientId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                return (await sender.Send(new ListClientBookings(clientId, from, to), cancellationToken))
                    .ToHttpResult(http, bookings => TypedResults.Ok(new BookingListResponse([.. bookings.Select(BookingResponse.From)])));
            })
            .WithName("BookingList")
            .WithSummary("Lists the signed-in client's own bookings in a time range.")
            .WithDescription("Returns 200 with {items}: only the caller's bookings, of every status, whose startsAt is at or after from and before to (from inclusive, to exclusive), ordered by startsAt then id. from and to are required ISO 8601 dates and times with an offset, for example 2027-01-15T00:00:00Z; encode a + in an offset as %2B. The range must be longer than zero and at most 90 days; a longer range is rejected, never cut. There is no pagination. Errors: 400 booking.validation.invalid_range when from or to is missing, is not an ISO 8601 date and time with an offset, or to is not after from; 400 booking.validation.range_too_long when the range is longer than 90 days; 401 without a valid token; 403 without the client role.")
            .RequireAuthorization(AuthorizationPolicies.Client)
            .Produces<BookingListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record BookingListResponse(IReadOnlyList<BookingResponse> Items)
    {
        public override string ToString() => nameof(BookingListResponse);
    }
}
