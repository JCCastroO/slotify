using System.Net;
using Microsoft.AspNetCore.Http;
using Slotify.Api.Networking;

namespace Slotify.Booking.Tests;

public class ClientKeyTests
{
    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:cb00:7109", "203.0.113.9")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    [InlineData("::1", "::/64")]
    public void Address_is_reduced_to_its_client_key(string address, string expected)
    {
        Assert.Equal(expected, ClientKey.From(IPAddress.Parse(address)));
    }

    [Fact]
    public void IPv4_and_its_mapped_form_share_a_key()
    {
        Assert.Equal(
            ClientKey.From(IPAddress.Parse("198.51.100.7")),
            ClientKey.From(IPAddress.Parse("::ffff:198.51.100.7")));
    }

    [Fact]
    public void Addresses_in_one_64_share_a_key_and_other_64s_do_not()
    {
        var first = ClientKey.From(IPAddress.Parse("2001:db8:1:2::1"));

        Assert.Equal(first, ClientKey.From(IPAddress.Parse("2001:db8:1:2:aaaa::2")));
        Assert.NotEqual(first, ClientKey.From(IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void Scope_id_does_not_change_the_key()
    {
        var scoped = IPAddress.Parse("fe80::1%12");

        Assert.Equal(ClientKey.From(IPAddress.Parse("fe80::1")), ClientKey.From(scoped));
        Assert.DoesNotContain('%', ClientKey.From(scoped));
    }

    [Fact]
    public void Missing_address_uses_one_shared_key()
    {
        Assert.Equal(ClientKey.Unknown, ClientKey.From((IPAddress?)null));
        Assert.Equal(ClientKey.Unknown, ClientKey.From(new DefaultHttpContext()));
    }

    [Fact]
    public void Key_is_read_from_the_connection_remote_address()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:192.0.2.5");

        Assert.Equal("192.0.2.5", ClientKey.From(context));
    }
}
