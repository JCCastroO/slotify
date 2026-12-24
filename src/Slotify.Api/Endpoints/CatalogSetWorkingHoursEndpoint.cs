using System.Globalization;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Identity.Contracts;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotify.Api.Endpoints;

internal static class CatalogSetWorkingHoursEndpoint
{
    public const long MaxBodyBytes = 16 * 1024;

    public const string OperationId = "CatalogSetWorkingHours";

    private static readonly string[] DayNames = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public static IEndpointRouteBuilder MapCatalogSetWorkingHours(this IEndpointRouteBuilder app)
    {
        app.MapPut("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/working-hours", async (string businessId, string professionalId, [FromBody] WorkingHoursBody? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                var parsedProfessionalId = ParseId(professionalId, "professional");
                if (request?.Days is null)
                {
                    throw new BadHttpRequestException("The body must have a days list.", StatusCodes.Status400BadRequest);
                }

                var command = new SetWorkingHours(ownerId, parsedBusinessId, parsedProfessionalId, [.. request.Days.Select(ToInput)]);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, schedule => TypedResults.Ok(ToBody(schedule)));
            })
            .WithName(OperationId)
            .WithSummary("Replaces the whole weekly working hours of a professional of a business owned by the signed-in user.")
            .WithDescription("Full-week replacement in one transaction: the saved week is exactly the body, and an empty days list clears it. Days are monday to sunday, times are local \"HH:mm\" on a 5-minute grid, an interval ends at 23:55 at the latest, a day has at most 4 intervals and touching intervals are allowed. Returns 200 with the saved week, days ordered monday to sunday and intervals by start. Returns 400 catalog.validation.invalid_interval (unknown or duplicate day, off-grid or malformed time, start not before end, too many intervals) or catalog.validation.intervals_overlap, with the field keys of the offending days and intervals, and nothing is changed. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id or body returns 400 bad_request. The schedule stays editable for an inactive professional.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<WorkingHoursBody>("application/json")
            .Produces<WorkingHoursBody>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    public static SwaggerGenOptions AddWorkingHoursExamples(this SwaggerGenOptions options)
    {
        options.OperationFilter<WorkingHoursExampleFilter>();
        return options;
    }

    private static DayInput ToInput(DayBody? day) =>
        new(
            Array.IndexOf(DayNames, day?.Day?.ToLowerInvariant()) + 1,
            day?.Intervals?.Select(interval => new IntervalInput(interval?.Start, interval?.End)).ToList());

    internal static WorkingHoursBody ToBody(WeeklySchedule schedule) =>
        new([.. schedule.Intervals
            .GroupBy(interval => IsoDay.ToIso(interval.Day))
            .OrderBy(group => group.Key)
            .Select(group => new DayBody(
                DayNames[group.Key - 1],
                [.. group.OrderBy(interval => interval.Start).Select(interval => new IntervalBody(Format(interval.Start), Format(interval.End)))]))]);

    private static string Format(TimeOnly time) => time.ToString("HH':'mm", CultureInfo.InvariantCulture);

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record WorkingHoursBody(IReadOnlyList<DayBody>? Days)
    {
        public override string ToString() => nameof(WorkingHoursBody);
    }

    internal sealed record DayBody(string? Day, IReadOnlyList<IntervalBody>? Intervals)
    {
        public override string ToString() => nameof(DayBody);
    }

    internal sealed record IntervalBody(string? Start, string? End)
    {
        public override string ToString() => nameof(IntervalBody);
    }

    private sealed class WorkingHoursExampleFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            if (!string.Equals(operation.OperationId, OperationId, StringComparison.Ordinal))
            {
                return;
            }

            SetExample(operation.RequestBody?.Content);
            SetExample(operation.Responses?["200"].Content);
        }

        private static void SetExample(IDictionary<string, IOpenApiMediaType>? content)
        {
            if (content is not null && content.TryGetValue("application/json", out var found) && found is OpenApiMediaType media)
            {
                media.Example = Example();
            }
        }

        private static JsonNode Example() => JsonNode.Parse("""
            {
              "days": [
                {
                  "day": "monday",
                  "intervals": [
                    { "start": "09:00", "end": "12:00" },
                    { "start": "13:00", "end": "18:00" }
                  ]
                },
                {
                  "day": "saturday",
                  "intervals": [ { "start": "09:00", "end": "13:00" } ]
                }
              ]
            }
            """)!;
    }
}
