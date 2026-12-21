using Slotify.Identity.Contracts;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class IdentityRolesTests
{
    [Fact]
    public void Contract_role_names_match_the_domain_roles()
    {
        Assert.Equal(IdentityRoles.Client, Role.Client.Value);
        Assert.Equal(IdentityRoles.Professional, Role.Professional.Value);
        Assert.Equal(IdentityRoles.Owner, Role.Owner.Value);
        Assert.Equal(Role.All.Count, typeof(IdentityRoles).GetFields().Count(field => field.IsLiteral));
    }
}
