using MediatR;
using Slotify.Api.Errors;
using Slotify.Api.Security;
using Slotify.Catalog.Application;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Endpoints;

internal static class CatalogReadServicesEndpoint
{
    public static IEndpointRouteBuilder MapCatalogReadServices(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/catalog/businesses/{businessId}/services", async (string businessId, string? isActive, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                return (await sender.Send(new ListServices(ownerId, parsedBusinessId, ParseIsActive(isActive)), cancellationToken))
                    .ToHttpResult(http, services => TypedResults.Ok(new ServiceListResponse(services.Select(ToResponse).ToList())));
            })
            .WithName("CatalogListServices")
            .WithSummary("Lists all services of a business owned by the signed-in user.")
            .WithDescription("Returns every service ordered by name then id, with no pagination: a business holds at most 100 services. Returns 404 catalog.not_found.business both when the business does not exist and when it belongs to another owner. Accepts an optional isActive=true or isActive=false query parameter to return only active or only inactive items; without it every item is returned. A malformed id or an isActive value other than true or false returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<ServiceListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        app.MapGet("/v1/catalog/businesses/{businessId}/services/{serviceId}", async (string businessId, string serviceId, ICurrentUser currentUser, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                if (currentUser.UserId is not { } ownerId)
                {
                    await http.RequestServices.GetRequiredService<ProblemAuthorizationResultHandler>().ChallengeAsync(http);
                    return Results.Empty;
                }

                var parsedBusinessId = ParseId(businessId, "business");
                var parsedServiceId = ParseId(serviceId, "service");
                return (await sender.Send(new GetService(ownerId, parsedBusinessId, parsedServiceId), cancellationToken))
                    .ToHttpResult(http, service => TypedResults.Ok(ToResponse(service)));
            })
            .WithName("CatalogGetService")
            .WithSummary("Reads a service of a business owned by the signed-in user.")
            .WithDescription("Returns 404 catalog.not_found.business when the business does not exist or belongs to another owner, and 404 catalog.not_found.service when the service does not exist or belongs to another business. A malformed id returns 400.")
            .RequireAuthorization(AuthorizationPolicies.Owner)
            .Produces<ServiceResponse>(StatusCodes.Status200OK)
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

    private static ServiceResponse ToResponse(ServiceDetails service) =>
        new(service.Id, service.BusinessId, service.Name, service.DurationMinutes, service.PriceInCents, service.Currency, service.IsActive);

    internal sealed record ServiceResponse(Guid Id, Guid BusinessId, string Name, int DurationMinutes, int PriceInCents, string Currency, bool IsActive)
    {
        public override string ToString() => nameof(ServiceResponse);
    }

    internal sealed record ServiceListResponse(IReadOnlyList<ServiceResponse> Items)
    {
        public override string ToString() => nameof(ServiceListResponse);
    }
}
