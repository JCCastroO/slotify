using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class BookingRescheduleEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapBookingReschedule(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/booking/bookings/{bookingId}/reschedule", async (string bookingId, [FromBody] RescheduleBookingRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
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

                var command = new RescheduleBooking(parsedBookingId, userId, request?.StartsAt, request?.ProfessionalId);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, booking => TypedResults.Ok(BookingGetEndpoint.BookingResponse.From(booking)));
            })
            .WithName("BookingReschedule")
            .WithSummary("Moves a booking to another slot, for its client or for the owner of its business.")
            .WithDescription("The body is startsAt, an ISO 8601 date and time with an offset that must be a time the slots endpoint would offer, and an optional professionalId (the booking keeps its professional when omitted). Returns 200 with the booking; moving a booking to the time and professional it already has returns 200 without changing it. Errors: 400 booking.validation.invalid_starts_at when startsAt is missing, has no offset or is not a real date and time; 400 booking.validation.invalid_request when professionalId is an empty id (a malformed id or body also returns 400 bad_request); 404 booking.not_found.booking when the booking does not exist or the caller is neither its client nor the owner of its business, so existence is not revealed; 404 booking.not_found.professional, booking.not_found.service or booking.not_found.business when it is unknown; 409 booking.conflict.slot_taken when an active booking overlaps the new time; 409 booking.conflict.booking_not_active when the booking is not active; 409 booking.conflict.item_inactive when the service or the professional is inactive; 422 booking.business.slot_not_offered when the time is outside working hours, off the grid, in the past, too far ahead or on a day off; 422 booking.business.service_not_offered when the professional does not do the service; 422 booking.business.change_window_closed when a client moves the booking less than 2 hours before its start (the owner is not limited by this window); 422 booking.business.booking_already_started when the start time has passed; 401 without a valid token; 403 without the client or owner role.")
            .RequireAuthorization(AuthorizationPolicies.ClientOrOwner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<RescheduleBookingRequest>("application/json")
            .Produces<BookingGetEndpoint.BookingResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record RescheduleBookingRequest(string? StartsAt, Guid? ProfessionalId)
    {
        public override string ToString() => nameof(RescheduleBookingRequest);
    }
}
