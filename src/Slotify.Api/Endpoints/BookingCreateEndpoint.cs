using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Slotify.Identity.Contracts;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotify.Api.Endpoints;

internal static class BookingCreateEndpoint
{
    public const long MaxBodyBytes = 8 * 1024;

    public const string OperationId = "BookingCreate";

    public const string IdempotencyKeyHeader = "Idempotency-Key";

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

                var command = new CreateBooking(parsedBusinessId, clientId, request?.ServiceId ?? Guid.Empty, request?.ProfessionalId ?? Guid.Empty, request?.StartsAt, SingleHeaderValue(http.Request.Headers[IdempotencyKeyHeader]));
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
                            booking.Status,
                            booking.ExpiresAt)));
            })
            .WithName(OperationId)
            .WithSummary("Books a slot for the signed-in client.")
            .WithDescription("The client comes only from the access token; any clientId in the body is ignored. startsAt is an ISO 8601 date and time with an offset and must be a time the slots endpoint would offer. The service name, duration and price are copied into the booking, which starts as pending with expiresAt 15 minutes after creation when the service price is above zero (the deposit must be paid before then), or as confirmed with a null expiresAt when the service is free. The status is therefore pending or confirmed. A replay returns the same status and expiresAt as the first response. The Location header is /v1/booking/bookings/{id}. The Idempotency-Key header is required: exactly one value of 1 to 100 visible ASCII characters (0x21 to 0x7E, so no space, control or non-ASCII character), case-sensitive and not trimmed; repeating the request with the same key and the same body returns the first booking again, and the same key with a different body returns 409. Errors: 400 booking.validation.idempotency_key_required when the header is missing, repeated, empty, longer than 100 characters or has a character outside 0x21 to 0x7E; 400 booking.validation.invalid_starts_at when startsAt is missing, has no offset or is not a real date and time; 400 booking.validation.invalid_request when the service or professional id is missing or empty (a malformed id or body also returns 400 bad_request); 404 booking.not_found.business, booking.not_found.service or booking.not_found.professional when it is unknown; 409 booking.conflict.item_inactive when the service or the professional is inactive; 409 booking.conflict.slot_taken when an active booking overlaps; 409 booking.conflict.idempotency_key_reused when the key was used with a different request; 422 booking.business.slot_not_offered when the time is outside working hours, off the grid, in the past, too far ahead or on a day off; 422 booking.business.service_not_offered when the professional does not do the service; 422 booking.business.unknown_time_zone when the business time zone is unknown; 401 without a valid token; 403 without the client role.")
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

    public static SwaggerGenOptions AddIdempotencyKeyHeader(this SwaggerGenOptions options)
    {
        options.OperationFilter<IdempotencyKeyHeaderFilter>();
        return options;
    }

    private static string? SingleHeaderValue(Microsoft.Extensions.Primitives.StringValues values) =>
        values.Count == 1 ? values[0] : null;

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
        string Status,
        DateTimeOffset? ExpiresAt)
    {
        public override string ToString() => nameof(CreateBookingResponse);
    }

    private sealed class IdempotencyKeyHeaderFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            if (!string.Equals(operation.OperationId, OperationId, StringComparison.Ordinal))
            {
                return;
            }

            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = IdempotencyKeyHeader,
                In = ParameterLocation.Header,
                Required = true,
                Description = "Idempotency key, exactly one value of 1 to 100 visible ASCII characters (0x21 to 0x7E). A missing, repeated, empty, too long or otherwise invalid key returns 400 booking.validation.idempotency_key_required.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = 100, Pattern = "^[\\x21-\\x7E]{1,100}$" },
            });
        }
    }
}
