using Microsoft.Extensions.Options;

namespace Slotify.Api.RateLimiting;

internal sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public const int MinimumPermitLimit = 1;

    public const int MaximumPermitLimit = 10_000;

    public static readonly TimeSpan MinimumWindow = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MaximumWindow = TimeSpan.FromHours(24);

    public RouteLimitOptions Register { get; set; } = new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) };

    public RouteLimitOptions SignIn { get; set; } = new() { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) };

    public RouteLimitOptions PixWebhook { get; set; } = new() { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) };
}

internal sealed class RouteLimitOptions
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; }
}

internal sealed class RateLimitingOptionsValidator : IValidateOptions<RateLimitingOptions>
{
    public ValidateOptionsResult Validate(string? name, RateLimitingOptions options)
    {
        var failures = new List<string>();
        Check(nameof(RateLimitingOptions.Register), options.Register, failures);
        Check(nameof(RateLimitingOptions.SignIn), options.SignIn, failures);
        Check(nameof(RateLimitingOptions.PixWebhook), options.PixWebhook, failures);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(string route, RouteLimitOptions? limit, List<string> failures)
    {
        var prefix = $"{RateLimitingOptions.SectionName}:{route}";
        if (limit is null)
        {
            failures.Add($"{prefix} must be set.");
            return;
        }

        if (limit.PermitLimit is < RateLimitingOptions.MinimumPermitLimit or > RateLimitingOptions.MaximumPermitLimit)
        {
            failures.Add($"{prefix}:PermitLimit must be between {RateLimitingOptions.MinimumPermitLimit} and {RateLimitingOptions.MaximumPermitLimit}.");
        }

        if (limit.Window < RateLimitingOptions.MinimumWindow || limit.Window > RateLimitingOptions.MaximumWindow)
        {
            failures.Add($"{prefix}:Window must be between 00:00:01 and 24:00:00.");
        }
    }
}
