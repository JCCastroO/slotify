using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

public class CurrentUserTests
{
    private static CurrentUser For(bool authenticated, params Claim[] claims)
    {
        var identity = new ClaimsIdentity(claims, authenticated ? "test" : null);
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
        return new CurrentUser(accessor);
    }

    [Fact]
    public void A_valid_subject_and_roles_are_exposed()
    {
        var id = Guid.NewGuid();

        var current = For(true, new Claim("sub", id.ToString()), new Claim("role", "client"), new Claim("role", "owner"));

        Assert.Equal(id, current.UserId);
        Assert.Equal(["client", "owner"], current.Roles);
    }

    [Fact]
    public void A_missing_subject_gives_no_user_id()
    {
        Assert.Null(For(true, new Claim("role", "client")).UserId);
    }

    [Fact]
    public void A_subject_that_is_not_a_guid_gives_no_user_id()
    {
        Assert.Null(For(true, new Claim("sub", "not-a-guid")).UserId);
    }

    [Fact]
    public void Duplicate_roles_are_returned_once()
    {
        var current = For(true, new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "client"), new Claim("role", "client"));

        Assert.Equal(["client"], current.Roles);
    }

    [Fact]
    public void An_unauthenticated_identity_with_claims_has_no_user_id_and_no_roles()
    {
        var current = For(false, new Claim("sub", Guid.NewGuid().ToString()), new Claim("role", "owner"));

        Assert.Null(current.UserId);
        Assert.Empty(current.Roles);
    }

    [Fact]
    public void Without_an_http_context_the_user_is_anonymous()
    {
        var current = new CurrentUser(new HttpContextAccessor());

        Assert.Null(current.UserId);
        Assert.Empty(current.Roles);
    }
}
