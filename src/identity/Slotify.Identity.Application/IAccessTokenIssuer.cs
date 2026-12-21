using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

public interface IAccessTokenIssuer
{
    AccessToken Issue(Guid userId, IReadOnlyCollection<Role> roles);
}

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"AccessToken {{ ExpiresAt = {ExpiresAt:O} }}";
}
