using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace Slotify.Api.Networking;

internal sealed class TrustedProxiesOptions
{
    public const string SectionName = "TrustedProxies";

    public const int MinimumForwardLimit = 1;

    public const int MaximumForwardLimit = 5;

    public string[] Addresses { get; set; } = [];

    public string[] Networks { get; set; } = [];

    public int ForwardLimit { get; set; } = 1;

    public bool IsConfigured => Addresses.Length > 0 || Networks.Length > 0;
}

internal sealed record TrustedProxyEntries(IReadOnlyList<IPAddress> Addresses, IReadOnlyList<IPNetwork> Networks, IReadOnlyList<string> Failures)
{
    private static readonly byte[] MappedPrefix = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff];

    public static TrustedProxyEntries Parse(TrustedProxiesOptions options)
    {
        var addresses = new List<IPAddress>();
        var networks = new List<IPNetwork>();
        var failures = new List<string>();

        for (var index = 0; index < options.Addresses.Length; index++)
        {
            var name = $"{TrustedProxiesOptions.SectionName}:Addresses:{index}";
            var text = options.Addresses[index]?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                failures.Add($"{name} must not be blank.");
            }
            else if (text.Contains('%'))
            {
                failures.Add($"{name} must not contain a scope id.");
            }
            else if (!IPAddress.TryParse(text, out var address) || !(text.Contains(':') || text.Count(c => c == '.') == 3))
            {
                failures.Add($"{name} is not a valid IP address.");
            }
            else
            {
                addresses.Add(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
            }
        }

        for (var index = 0; index < options.Networks.Length; index++)
        {
            var name = $"{TrustedProxiesOptions.SectionName}:Networks:{index}";
            var text = options.Networks[index]?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                failures.Add($"{name} must not be blank.");
            }
            else if (text.Contains('%') || !IPNetwork.TryParse(text, out var network))
            {
                failures.Add($"{name} is not a valid network in CIDR notation, such as 10.0.0.0/8.");
            }
            else
            {
                var normalized = Normalize(network);
                if (CoversEveryAddress(normalized))
                {
                    failures.Add($"{name} covers every address and cannot be trusted.");
                }
                else
                {
                    networks.Add(normalized);
                }
            }
        }

        if (options.ForwardLimit is < TrustedProxiesOptions.MinimumForwardLimit or > TrustedProxiesOptions.MaximumForwardLimit)
        {
            failures.Add($"{TrustedProxiesOptions.SectionName}:ForwardLimit must be between {TrustedProxiesOptions.MinimumForwardLimit} and {TrustedProxiesOptions.MaximumForwardLimit}.");
        }

        return new TrustedProxyEntries(addresses, networks, failures);
    }

    private static IPNetwork Normalize(IPNetwork network) =>
        network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength >= 96
            ? new IPNetwork(network.BaseAddress.MapToIPv4(), network.PrefixLength - 96)
            : network;

    private static bool CoversEveryAddress(IPNetwork network)
    {
        if (network.PrefixLength == 0)
        {
            return true;
        }

        if (network.BaseAddress.AddressFamily != AddressFamily.InterNetworkV6 || network.PrefixLength > 96)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[16];
        network.BaseAddress.TryWriteBytes(bytes, out _);
        for (var bit = 0; bit < network.PrefixLength; bit++)
        {
            var mask = 0x80 >> (bit % 8);
            if ((bytes[bit / 8] & mask) != (MappedPrefix[bit / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }
}

internal sealed class TrustedProxiesOptionsValidator(IConfiguration configuration) : IValidateOptions<TrustedProxiesOptions>
{
    public const string AutomaticModeKey = "FORWARDEDHEADERS_ENABLED";

    public ValidateOptionsResult Validate(string? name, TrustedProxiesOptions options)
    {
        var failures = new List<string>(TrustedProxyEntries.Parse(options).Failures);

        if (string.Equals(configuration[AutomaticModeKey], "true", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                "The framework's automatic forwarded headers mode (ASPNETCORE_FORWARDEDHEADERS_ENABLED=true) is enabled. "
                + "It trusts any sender and bypasses the TrustedProxies configuration. Disable it and configure "
                + $"{TrustedProxiesOptions.SectionName} instead; the AppHost already calls DisableForwardedHeaders().");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
