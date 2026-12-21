using Microsoft.AspNetCore.Http;
using Slotify.Identity.Contracts;

namespace Slotify.Identity.Infrastructure;

internal sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private const string SubjectClaimType = "sub";

    public Guid? UserId
    {
        get
        {
            var principal = accessor.HttpContext?.User;
            return principal?.Identity?.IsAuthenticated == true
                && Guid.TryParse(principal.FindFirst(SubjectClaimType)?.Value, out var id)
                ? id
                : null;
        }
    }

    public IReadOnlyCollection<string> Roles =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } principal
            ? principal.FindAll(AccessTokenIssuer.RoleClaimType).Select(claim => claim.Value).Distinct().ToList()
            : [];
}
