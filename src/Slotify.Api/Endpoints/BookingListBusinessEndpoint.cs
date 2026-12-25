using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;
using static Slotify.Api.Endpoints.BookingListEndpoint;
using static Slotify.Api.Endpoints.BookingGetEndpoint;

namespace Slotify.Api.Endpoints;

internal static class BookingListBusinessEndpoint
{
    public static IEndpointRouteBuilder MapBookingListBusiness(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/booking/businesses/{businessId}/bookings", async (string businessId, string? from, string? to, string? professionalId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                if (!Guid.TryParse(businessId, out var parsedBusinessId))
                {
                    throw new BadHttpRequestException("The business id is not a valid GUID.", StatusCodes.Status400BadRequest);
                }

                Guid? parsedProfessionalId = null;
                if (professionalId is not null)
                {
                    if (!Guid.TryParse(professionalId, out var parsed))
                    {
                        throw new BadHttpRequestException("The professional id is not a valid GUID.", StatusCodes.Status400BadRequest);
                    }

                    parsedProfessionalId = parsed;
                }

                return (await sender.Send(new ListBusinessBookings(parsedBusinessId, ownerId, from, to, parsedProfessionalId), cancellationToken))
                    .ToHttpResult(http, bookings => TypedResults.Ok(new BookingListResponse([.. bookings.Select(BookingResponse.From)])));
            })
            .WithName("BookingListBusiness")
            .WithSummary("Lists the bookings of one of the owner's businesses in a time range.")
            .WithDescription("Returns 200 with {items}: the bookings of the business, of every status, whose startsAt is at or after from and before to (from inclusive, to exclusive), ordered by startsAt then id. Use it to find the bookings affected by a change of working hours. from and to are required ISO 8601 dates and times with an offset, for example 2027-01-15T00:00:00Z; encode a + in an offset as %2B. The optional professionalId keeps only that professional's bookings and combines with the range; an id that is not a professional of the business simply returns an empty list. The range must be longer than zero and at most 31 days (exactly 31 is allowed); a longer range is rejected, never cut. There is no pagination. Errors: 404 booking.not_found.business both when the business does not exist and when it belongs to another owner; 400 booking.validation.invalid_range when from or to is missing, is not an ISO 8601 date and time with an offset, or to is not after from; 400 booking.validation.range_too_long when the range is longer than 31 days; a malformed id returns 400 bad_request; 401 without a valid token; 403 without the owner role.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<BookingListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }
}
