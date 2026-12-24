using System.Globalization;
using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogListDaysOffEndpoint
{
    public const string OperationId = "CatalogListDaysOff";

    public static IEndpointRouteBuilder MapCatalogListDaysOff(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/days-off", async (string businessId, string professionalId, string? from, string? to, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var query = new ListDaysOff(ownerId, ParseId(businessId, "business"), ParseId(professionalId, "professional"), from, to);
                return (await sender.Send(query, cancellationToken))
                    .ToHttpResult(http, daysOff => TypedResults.Ok(new DayOffListResponse(
                        daysOff.Select(d => new DayOffItem(d.Id, Format(d.StartDate), Format(d.EndDate))).ToList())));
            })
            .WithName(OperationId)
            .WithSummary("Lists the days off of a professional of a business owned by the signed-in user that intersect a date range.")
            .WithDescription("Both from and to are required, in the yyyy-MM-dd format. A day off is returned when it intersects the range, and a day off that only touches from or to is included. Items are ordered by startDate then id, with no pagination. Returns 400 catalog.validation.day_off_range_invalid, with the field keys from and to, when a value is missing or malformed, to is before from, or the range has more than 366 days. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400 bad_request.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<DayOffListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    internal sealed record DayOffItem(Guid Id, string StartDate, string EndDate)
    {
        public override string ToString() => nameof(DayOffItem);
    }

    internal sealed record DayOffListResponse(IReadOnlyList<DayOffItem> Items)
    {
        public override string ToString() => nameof(DayOffListResponse);
    }
}
