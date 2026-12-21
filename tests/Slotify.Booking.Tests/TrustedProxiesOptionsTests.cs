using System.Net;
using Microsoft.Extensions.Configuration;
using Slotify.Api.Networking;

namespace Slotify.Booking.Tests;

public class TrustedProxiesOptionsTests
{
    private static TrustedProxiesOptions Options(string[]? addresses = null, string[]? networks = null, int forwardLimit = 1) =>
        new() { Addresses = addresses ?? [], Networks = networks ?? [], ForwardLimit = forwardLimit };

    private static IReadOnlyList<string> Failures(TrustedProxiesOptions options, params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)))
            .Build();
        var result = new TrustedProxiesOptionsValidator(configuration).Validate(null, options);
        return result.Failures?.ToArray() ?? [];
    }

    [Fact]
    public void Defaults_trust_nothing_and_are_valid()
    {
        var options = new TrustedProxiesOptions();

        Assert.False(options.IsConfigured);
        Assert.Equal(1, options.ForwardLimit);
        Assert.Empty(Failures(options));
    }

    [Fact]
    public void Valid_addresses_and_networks_are_accepted_and_normalized()
    {
        var options = Options(
            addresses: ["10.0.0.1", " 2001:db8::1 ", "::ffff:10.0.0.2"],
            networks: ["192.168.0.0/16", "2001:db8::/32", "::ffff:172.16.0.0/108"],
            forwardLimit: 5);

        var entries = TrustedProxyEntries.Parse(options);

        Assert.Empty(Failures(options));
        Assert.Equal([IPAddress.Parse("10.0.0.1"), IPAddress.Parse("2001:db8::1"), IPAddress.Parse("10.0.0.2")], entries.Addresses);
        Assert.Equal(["192.168.0.0/16", "2001:db8::/32", "172.16.0.0/12"], entries.Networks.Select(network => network.ToString()));
    }

    [Fact]
    public void Non_canonical_network_is_normalized_to_its_base_address()
    {
        var entries = TrustedProxyEntries.Parse(Options(networks: ["10.0.0.5/8"]));

        Assert.Equal("10.0.0.0/8", Assert.Single(entries.Networks).ToString());
    }

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("10.0.0")]
    [InlineData("1")]
    [InlineData("300.1.1.1")]
    [InlineData("10.0.0.0/8")]
    [InlineData("fe80::1%12")]
    [InlineData("")]
    [InlineData("   ")]
    public void Invalid_address_is_reported(string address)
    {
        var failure = Assert.Single(Failures(Options(addresses: [address])));

        Assert.Contains("TrustedProxies:Addresses:0", failure);
    }

    [Theory]
    [InlineData("10.0.0.0")]
    [InlineData("10.0.0.0/33")]
    [InlineData("2001:db8::/129")]
    [InlineData("10.0.0.0/-1")]
    [InlineData("abc/8")]
    [InlineData("fe80::%12/64")]
    [InlineData("")]
    [InlineData(" ")]
    public void Invalid_network_is_reported(string network)
    {
        var failure = Assert.Single(Failures(Options(networks: [network])));

        Assert.Contains("TrustedProxies:Networks:0", failure);
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("0.0.0.5/0")]
    [InlineData("::/0")]
    [InlineData("0::0/0")]
    [InlineData("::ffff:0:0/96")]
    [InlineData("::ffff:0.0.0.0/96")]
    [InlineData("::/16")]
    [InlineData("::/80")]
    public void Network_covering_every_address_is_reported(string network)
    {
        var failure = Assert.Single(Failures(Options(networks: [network])));

        Assert.Contains("covers every address", failure);
    }

    [Theory]
    [InlineData("0.0.0.0/1")]
    [InlineData("::/96")]
    [InlineData("::ffff:0:0/104")]
    [InlineData("8000::/1")]
    [InlineData("2001:db8::/32")]
    public void Large_but_partial_network_is_accepted(string network)
    {
        Assert.Empty(Failures(Options(networks: [network])));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Forward_limit_out_of_range_is_reported(int limit)
    {
        var failure = Assert.Single(Failures(Options(addresses: ["10.0.0.1"], forwardLimit: limit)));

        Assert.Contains("ForwardLimit", failure);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Forward_limit_bounds_are_accepted(int limit)
    {
        Assert.Empty(Failures(Options(addresses: ["10.0.0.1"], forwardLimit: limit)));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    public void Automatic_forwarded_headers_mode_is_refused_with_a_clear_message(string value)
    {
        var failure = Assert.Single(Failures(new TrustedProxiesOptions(), (TrustedProxiesOptionsValidator.AutomaticModeKey, value)));

        Assert.Contains("ASPNETCORE_FORWARDEDHEADERS_ENABLED", failure);
        Assert.Contains("TrustedProxies", failure);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("1")]
    public void Other_values_of_the_automatic_mode_key_are_not_the_automatic_mode(string value)
    {
        Assert.Empty(Failures(new TrustedProxiesOptions(), (TrustedProxiesOptionsValidator.AutomaticModeKey, value)));
    }
}
