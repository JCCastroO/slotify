using Slotify.Identity.Contracts;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class IdentityRolesTests
{
    [Fact]
    public void Contract_role_names_match_the_domain_roles()
    {
        Assert.Equal(Role.Client.Value, IdentityRoles.Client);
        Assert.Equal(Role.Professional.Value, IdentityRoles.Professional);
        Assert.Equal(Role.Owner.Value, IdentityRoles.Owner);
        Assert.Equal(Role.All.Count, typeof(IdentityRoles).GetFields().Count(field => field.IsLiteral));
    }
}
