using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class BookingCreateEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public static IEndpointRouteBuilder MapBookingCreate(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/booking/businesses/{businessId}/bookings", async (string businessId, [FromBody] CreateBookingRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } clientId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                if (!Guid.TryParse(businessId, out var parsedBusinessId))
                {
                    throw new BadHttpRequestException("The business id is not a valid GUID.", StatusCodes.Status400BadRequest);
                }

                var command = new CreateBooking(parsedBusinessId, clientId, request?.ServiceId ?? Guid.Empty, request?.ProfessionalId ?? Guid.Empty, request?.StartsAt, http.Request.Headers.TryGetValue("Idempotency-Key", out var idempotencyKey) ? idempotencyKey.ToString() : null);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, booking => TypedResults.Created(
                        $"/v1/booking/bookings/{booking.Id}",
                        new CreateBookingResponse(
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
            .WithName("BookingCreate")
            .WithSummary("Books a slot for the signed-in client.")
            .WithDescription("The client comes only from the access token; any clientId in the body is ignored. startsAt is an ISO 8601 date and time with an offset and must be a time the slots endpoint would offer. The service name, duration and price are copied into the booking, which starts as confirmed. The Location header is /v1/booking/bookings/{id}. Errors: 400 booking.validation.invalid_starts_at when startsAt is missing, has no offset or is not a real date and time; 400 booking.validation.invalid_request when the service or professional id is missing or empty (a malformed id or body also returns 400 bad_request); 404 booking.not_found.business, booking.not_found.service or booking.not_found.professional when it is unknown; 409 booking.conflict.item_inactive when the service or the professional is inactive; 409 booking.conflict.slot_taken when an active booking overlaps; 422 booking.business.slot_not_offered when the time is outside working hours, off the grid, in the past, too far ahead or on a day off; 422 booking.business.service_not_offered when the professional does not do the service; 422 booking.business.unknown_time_zone when the business time zone is unknown; 401 without a valid token; 403 without the client role.")
            .RequireAuthorization(AuthorizationPolicies.Client)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<CreateBookingRequest>("application/json")
            .Produces<CreateBookingResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record CreateBookingRequest(Guid? ServiceId, Guid? ProfessionalId, string? StartsAt)
    {
        public override string ToString() => nameof(CreateBookingRequest);
    }

    internal sealed record CreateBookingResponse(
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
        public override string ToString() => nameof(CreateBookingResponse);
    }
}
