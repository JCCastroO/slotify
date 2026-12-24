using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogAddDayOffEndpoint
{
    public const long MaxBodyBytes = 4 * 1024;

    public const string OperationId = "CatalogAddDayOff";

    public static IEndpointRouteBuilder MapCatalogAddDayOff(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/days-off", async (string businessId, string professionalId, [FromBody] DayOffRequest? request, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var command = new AddDayOff(ownerId, ParseId(businessId, "business"), ParseId(professionalId, "professional"), request?.StartDate, request?.EndDate);
                return (await sender.Send(command, cancellationToken))
                    .ToHttpResult(http, dayOff => TypedResults.Json(
                        new DayOffResponse(dayOff.Id, Format(dayOff.StartDate), Format(dayOff.EndDate)),
                        statusCode: StatusCodes.Status201Created));
            })
            .WithName(OperationId)
            .WithSummary("Adds a day off to a professional of a business owned by the signed-in user.")
            .WithDescription("A day off is a range of whole local dates, both ends included, in the yyyy-MM-dd format; one day uses the same date twice. The range has at most 366 days, a day off in the past is accepted, and there is no reason field. Returns 201 with the id and the dates; there is no Location header because there is no read by id. Returns 400 catalog.validation.day_off_invalid, with the field keys startDate and endDate, when a date is missing or malformed, the end is before the start or the range has more than 366 days. Returns 409 catalog.conflict.day_off_overlap when the range overlaps a day off of the same professional (touching ranges are accepted); of two overlapping requests sent at the same time, exactly one succeeds. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id or body returns 400 bad_request. Days off stay editable for an inactive professional.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes))
            .Accepts<DayOffRequest>("application/json")
            .Produces<DayOffResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record DayOffRequest(string? StartDate, string? EndDate)
    {
        public override string ToString() => nameof(DayOffRequest);
    }

    internal sealed record DayOffResponse(Guid Id, string StartDate, string EndDate)
    {
        public override string ToString() => nameof(DayOffResponse);
    }
}
