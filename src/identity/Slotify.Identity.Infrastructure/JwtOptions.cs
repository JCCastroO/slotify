using System.Text;
using Microsoft.Extensions.Options;

namespace Slotify.Identity.Infrastructure;

internal sealed class JwtOptions
{
    public const string SectionName = "Identity:Jwt";

    public const int MinimumSigningKeyBytes = 32;

    public static readonly TimeSpan MinimumLifetime = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromHours(24);

    public string? SigningKey { get; set; }

    public string Issuer { get; set; } = "slotify";

    public string Audience { get; set; } = "slotify-api";

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(60);
}

internal sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            failures.Add($"{JwtOptions.SectionName}:SigningKey is required.");
        }
        else if (Encoding.UTF8.GetByteCount(options.SigningKey) < JwtOptions.MinimumSigningKeyBytes)
        {
            failures.Add($"{JwtOptions.SectionName}:SigningKey must be at least {JwtOptions.MinimumSigningKeyBytes} bytes in UTF-8.");
        }

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add($"{JwtOptions.SectionName}:Issuer must not be blank.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add($"{JwtOptions.SectionName}:Audience must not be blank.");
        }

        if (options.AccessTokenLifetime < JwtOptions.MinimumLifetime || options.AccessTokenLifetime > JwtOptions.MaximumLifetime)
        {
            failures.Add($"{JwtOptions.SectionName}:AccessTokenLifetime must be between {JwtOptions.MinimumLifetime} and {JwtOptions.MaximumLifetime}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
