using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogGetWorkingHoursEndpoint
{
    public const string OperationId = "CatalogGetWorkingHours";

    public static IEndpointRouteBuilder MapCatalogGetWorkingHours(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{businessId}/professionals/{professionalId}/working-hours", async (string businessId, string professionalId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var query = new GetWorkingHours(ownerId, ParseId(businessId, "business"), ParseId(professionalId, "professional"));
                return (await sender.Send(query, cancellationToken))
                    .ToHttpResult(http, schedule => TypedResults.Ok(CatalogSetWorkingHoursEndpoint.ToBody(schedule)));
            })
            .WithName(OperationId)
            .WithSummary("Gets the weekly working hours of a professional of a business owned by the signed-in user.")
            .WithDescription("Returns 200 with the same shape the PUT accepts: days ordered monday to sunday and intervals by start, times as local \"HH:mm\". A week without intervals returns { \"days\": [] }. Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400 bad_request.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<CatalogSetWorkingHoursEndpoint.WorkingHoursBody>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);
}
