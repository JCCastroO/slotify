using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;

namespace Slotify.Api.Endpoints;

internal static class CatalogOfferedServicesEndpoint
{
    public static IEndpointRouteBuilder MapCatalogOfferedServices(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{businessId}/offered-services", async (string businessId, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                var parsedBusinessId = Guid.TryParse(businessId, out var id)
                    ? id
                    : throw new BadHttpRequestException("The business id is not a valid GUID.", StatusCodes.Status400BadRequest);

                return (await sender.Send(new ListOfferedServices(parsedBusinessId), cancellationToken))
                    .ToHttpResult(http, offered => TypedResults.Ok(new OfferedServicesResponse(
                        offered.BusinessId,
                        offered.Services
                            .Select(service => new OfferedServiceItem(
                                service.Id,
                                service.Name,
                                service.DurationMinutes,
                                service.PriceInCents,
                                service.Currency,
                                service.Professionals.Select(professional => new OfferedProfessionalItem(professional.Id, professional.Name)).ToList()))
                            .ToList())));
            })
            .WithName("CatalogListOfferedServices")
            .WithSummary("Lists the active services of a business with their active professionals, for any signed-in user.")
            .WithDescription("Public read for any authenticated user, a documented exception to the ownership rule (ADR 0015 section 4). Returns only active services, ordered by name then id, each with the active professionals who perform it (id and name only, ordered by name then id). A service without an active professional is listed with an empty professionals array. Never returns isActive, the owner or inactive items. Returns 404 catalog.not_found.business when the business does not exist. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Authenticated)
            .Produces<OfferedServicesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    internal sealed record OfferedProfessionalItem(Guid Id, string Name)
    {
        public override string ToString() => nameof(OfferedProfessionalItem);
    }

    internal sealed record OfferedServiceItem(Guid Id, string Name, int DurationMinutes, int PriceInCents, string Currency, IReadOnlyList<OfferedProfessionalItem> Professionals)
    {
        public override string ToString() => nameof(OfferedServiceItem);
    }

    internal sealed record OfferedServicesResponse(Guid BusinessId, IReadOnlyList<OfferedServiceItem> Services)
    {
        public override string ToString() => nameof(OfferedServicesResponse);
    }
}
