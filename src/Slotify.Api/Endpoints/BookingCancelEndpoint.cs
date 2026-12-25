using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class BookingCancelEndpoint
{
    public static IEndpointRouteBuilder MapBookingCancel(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/booking/bookings/{bookingId}/cancel", async (string bookingId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } userId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                if (!Guid.TryParse(bookingId, out var parsedBookingId))
                {
                    throw new BadHttpRequestException("The booking id is not a valid GUID.", StatusCodes.Status400BadRequest);
                }

                var result = await sender.Send(new CancelBooking(parsedBookingId, userId), cancellationToken);
                return result.IsSuccess
                    ? TypedResults.NoContent()
                    : http.RequestServices.GetRequiredService<ResultProblemMapper>().Map(result.Exception, http);
            })
            .WithName("BookingCancel")
            .WithSummary("Cancels a booking, for its client or for the owner of its business.")
            .WithDescription("Returns 204 with no body, and repeating the request on a booking that is already cancelled returns 204 again without changing it. Errors: 404 booking.not_found.booking when the booking does not exist or the caller is neither its client nor the owner of its business, so existence is not revealed; 422 booking.business.change_window_closed when a client cancels less than 2 hours before the start (the owner is not limited by this window); 422 booking.business.booking_already_started when the start time has passed; 409 booking.conflict.booking_not_active when the booking has expired; a malformed id returns 400 bad_request; 401 without a valid token; 403 without the client or owner role.")
            .RequireAuthorization(AuthorizationPolicies.ClientOrOwner)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }
}
