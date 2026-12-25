using System.Text.Json.Nodes;
using MediatR;
using Microsoft.OpenApi;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Booking.Application;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotify.Api.Endpoints;

internal static class BookingListSlotsEndpoint
{
    public const string OperationId = "BookingListSlots";

    public static IEndpointRouteBuilder MapBookingListSlots(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/booking/businesses/{businessId}/services/{serviceId}/slots", async (string businessId, string serviceId, string? date, string? professionalId, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                var query = new GetAvailableSlots(
                    ParseId(businessId, "business"),
                    ParseId(serviceId, "service"),
                    string.IsNullOrEmpty(professionalId) ? null : ParseId(professionalId, "professional"),
                    date);

                return (await sender.Send(query, cancellationToken))
                    .ToHttpResult(http, slots => TypedResults.Ok(new SlotsResponse(
                        slots.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        slots.TimeZoneId,
                        [.. slots.Slots.Select(slot => new SlotItem(slot.ProfessionalId, slot.StartsAt, slot.EndsAt))])));
            })
            .WithName(OperationId)
            .WithSummary("Lists the bookable slots of a service on a day, for any signed-in user.")
            .WithDescription("Returns 200 with the date, the business time zone and the slots ordered by start then professional id, with times as ISO 8601 with the business UTC offset. A past date, or one more than 60 days ahead, returns an empty list. The optional professionalId restricts the search to one professional. Errors: 400 booking.validation.invalid_date when date is missing or is not a real yyyy-MM-dd date (a malformed id also returns 400 bad_request); 404 booking.not_found.service when the business or the service is unknown or inactive; 404 booking.not_found.professional when the professional is unknown, inactive or does not perform the service; 401 without a valid token.")
            .RequireAuthorization(AuthorizationPolicies.Authenticated)
            .Produces<SlotsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    public static SwaggerGenOptions AddSlotsExamples(this SwaggerGenOptions options)
    {
        options.OperationFilter<SlotsExampleFilter>();
        return options;
    }

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record SlotItem(Guid ProfessionalId, DateTimeOffset StartsAt, DateTimeOffset EndsAt)
    {
        public override string ToString() => nameof(SlotItem);
    }

    internal sealed record SlotsResponse(string Date, string TimeZone, IReadOnlyList<SlotItem> Slots)
    {
        public override string ToString() => nameof(SlotsResponse);
    }

    private sealed class SlotsExampleFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            if (!string.Equals(operation.OperationId, OperationId, StringComparison.Ordinal))
            {
                return;
            }

            var content = operation.Responses?["200"].Content;
            if (content is not null && content.TryGetValue("application/json", out var found) && found is OpenApiMediaType media)
            {
                media.Example = Example();
            }
        }

        private static JsonNode Example() => JsonNode.Parse("""
            {
              "date": "2027-01-15",
              "timeZone": "America/Sao_Paulo",
              "slots": [
                {
                  "professionalId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
                  "startsAt": "2027-01-15T09:00:00-03:00",
                  "endsAt": "2027-01-15T10:00:00-03:00"
                }
              ]
            }
            """)!;
    }
}
