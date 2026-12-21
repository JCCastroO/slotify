using Microsoft.Extensions.Options;

namespace Slotify.Identity.Infrastructure;

internal sealed class SignInBlockOptions
{
    public const string SectionName = "Identity:SignInBlock";

    public const int MinimumFailedAttempts = 3;

    public const int MaximumFailedAttempts = 100;

    public const int MinimumTrackedKeys = 1_000;

    public const int MaximumTrackedKeys = 1_000_000;

    public static readonly TimeSpan MinimumWindow = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan MaximumWindow = TimeSpan.FromHours(24);

    public int MaxFailedAttempts { get; set; } = 5;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(15);

    public int MaxTrackedKeys { get; set; } = 100_000;
}

internal sealed class SignInBlockOptionsValidator : IValidateOptions<SignInBlockOptions>
{
    public ValidateOptionsResult Validate(string? name, SignInBlockOptions options)
    {
        var failures = new List<string>();

        if (options.MaxFailedAttempts is < SignInBlockOptions.MinimumFailedAttempts or > SignInBlockOptions.MaximumFailedAttempts)
        {
            failures.Add($"{SignInBlockOptions.SectionName}:MaxFailedAttempts must be between {SignInBlockOptions.MinimumFailedAttempts} and {SignInBlockOptions.MaximumFailedAttempts}.");
        }

        if (options.Window < SignInBlockOptions.MinimumWindow || options.Window > SignInBlockOptions.MaximumWindow)
        {
            failures.Add($"{SignInBlockOptions.SectionName}:Window must be between 00:01:00 and 24:00:00.");
        }

        if (options.MaxTrackedKeys is < SignInBlockOptions.MinimumTrackedKeys or > SignInBlockOptions.MaximumTrackedKeys)
        {
            failures.Add($"{SignInBlockOptions.SectionName}:MaxTrackedKeys must be between {SignInBlockOptions.MinimumTrackedKeys} and {SignInBlockOptions.MaximumTrackedKeys}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
