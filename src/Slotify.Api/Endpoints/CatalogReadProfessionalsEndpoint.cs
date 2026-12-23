using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogReadProfessionalsEndpoint
{
    public static IEndpointRouteBuilder MapCatalogReadProfessionals(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{businessId}/professionals", async (string businessId, string? isActive, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                return (await sender.Send(new ListProfessionals(ownerId, parsedBusinessId, ParseIsActive(isActive)), cancellationToken))
                    .ToHttpResult(http, professionals => TypedResults.Ok(new ProfessionalListResponse(professionals.Select(ToResponse).ToList())));
            })
            .WithName("CatalogListProfessionals")
            .WithSummary("Lists all professionals of a business owned by the signed-in user.")
            .WithDescription("Returns every professional ordered by name then id, with no pagination: a business holds at most 50 professionals. Returns 404 catalog.not_found.business both when the business does not exist and when it belongs to another owner. Accepts an optional isActive=true or isActive=false query parameter to return only active or only inactive items; without it every item is returned. A malformed id or an isActive value other than true or false returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<ProfessionalListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/v1/catalog/businesses/{businessId}/professionals/{professionalId}", async (string businessId, string professionalId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                var parsedProfessionalId = ParseId(professionalId, "professional");
                return (await sender.Send(new GetProfessional(ownerId, parsedBusinessId, parsedProfessionalId), cancellationToken))
                    .ToHttpResult(http, professional => TypedResults.Ok(ToDetailResponse(professional)));
            })
            .WithName("CatalogGetProfessional")
            .WithSummary("Reads a professional of a business owned by the signed-in user.")
            .WithDescription("Includes serviceIds, the ids of every service assigned to the professional, including inactive services (deactivating a service keeps its assignments); consumers must check each service's isActive before treating it as bookable.Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.professional when the professional does not exist or belongs to another business. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<ProfessionalDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static bool? ParseIsActive(string? value) =>
        value is null
            ? null
            : bool.TryParse(value, out var isActive)
                ? isActive
                : throw new BadHttpRequestException("The isActive filter must be true or false.", StatusCodes.Status400BadRequest);

    private static Guid ParseId(string value, string name) =>
        Guid.TryParse(value, out var id)
            ? id
            : throw new BadHttpRequestException($"The {name} id is not a valid GUID.", StatusCodes.Status400BadRequest);

    private static ProfessionalResponse ToResponse(ProfessionalDetails professional) =>
        new(professional.Id, professional.BusinessId, professional.Name, professional.IsActive);

    private static ProfessionalDetailResponse ToDetailResponse(ProfessionalDetails professional) =>
        new(professional.Id, professional.BusinessId, professional.Name, professional.IsActive, professional.ServiceIds);

    internal sealed record ProfessionalDetailResponse(Guid Id, Guid BusinessId, string Name, bool IsActive, IReadOnlyCollection<Guid> ServiceIds)
    {
        public override string ToString() => nameof(ProfessionalDetailResponse);
    }

    internal sealed record ProfessionalResponse(Guid Id, Guid BusinessId, string Name, bool IsActive)
    {
        public override string ToString() => nameof(ProfessionalResponse);
    }

    internal sealed record ProfessionalListResponse(IReadOnlyList<ProfessionalResponse> Items)
    {
        public override string ToString() => nameof(ProfessionalListResponse);
    }
}
