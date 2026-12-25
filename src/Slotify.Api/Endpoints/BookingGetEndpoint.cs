using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class BookingGetEndpoint
{
    public static IEndpointRouteBuilder MapBookingGet(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/booking/bookings/{bookingId}", async (string bookingId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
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

                return (await sender.Send(new GetBooking(parsedBookingId, userId), cancellationToken))
                    .ToHttpResult(http, booking => TypedResults.Ok(new BookingResponse(
                        booking.Id,
                        booking.BusinessId,
                        booking.ProfessionalId,
                        booking.ServiceId,
                        booking.ClientId,
                        booking.StartsAt,
                        booking.EndsAt,
                        booking.ServiceName,
                        booking.DurationMinutes,
                        booking.PriceInCents,
                        booking.Currency,
                        booking.Status)));
            })
            .WithName("BookingGet")
            .WithSummary("Reads a booking, for its client or for the owner of its business.")
            .WithDescription("Returns 200 with the booking when the signed-in user is the client who made it or the owner of the booking's business. Returns 404 booking.not_found.booking both when the booking does not exist and when the caller may not see it, so existence is not revealed. A malformed id returns 400 bad_request; 401 without a valid token.")
            .RequireAuthorization(AuthorizationPolicies.Authenticated)
            .Produces<BookingResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record BookingResponse(
        Guid Id,
        Guid BusinessId,
        Guid ProfessionalId,
        Guid ServiceId,
        Guid ClientId,
        DateTimeOffset StartsAt,
        DateTimeOffset EndsAt,
        string ServiceName,
        int DurationMinutes,
        int PriceInCents,
        string Currency,
        string Status)
    {
        public override string ToString() => nameof(BookingResponse);
    }
}
