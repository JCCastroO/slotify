using Microsoft.AspNetCore.Authorization;
using Slotify.Identity.Contracts;

namespace Slotify.Api.Security;

internal static class AuthorizationPolicies
{
    public const string Authenticated = "authenticated";

    public const string Client = IdentityRoles.Client;

    public const string Professional = IdentityRoles.Professional;

    public const string Owner = IdentityRoles.Owner;

    public const string ClientOrOwner = "client-or-owner";

    public static IServiceCollection AddRolePolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(Authenticated, policy => policy.RequireAuthenticatedUser())
            .AddPolicy(Client, policy => policy.RequireRole(IdentityRoles.Client))
            .AddPolicy(Professional, policy => policy.RequireRole(IdentityRoles.Professional))
            .AddPolicy(Owner, policy => policy.RequireRole(IdentityRoles.Owner))
            .AddPolicy(ClientOrOwner, policy => policy.RequireRole(IdentityRoles.Client, IdentityRoles.Owner));
        services.AddSingleton<ProblemAuthorizationResultHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler>(provider => provider.GetRequiredService<ProblemAuthorizationResultHandler>());
        return services;
    }
}
