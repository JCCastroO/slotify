using System.Text;
using Microsoft.Extensions.Options;

namespace Slotify.Payments.Infrastructure;

internal sealed class PaymentsWebhookOptions
{
    public const string SectionName = "Payments:Webhook";

    public const int MinimumSigningSecretBytes = 32;

    public string? SigningSecret { get; set; }
}

internal sealed class PaymentsWebhookOptionsValidator : IValidateOptions<PaymentsWebhookOptions>
{
    public ValidateOptionsResult Validate(string? name, PaymentsWebhookOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SigningSecret))
        {
            return ValidateOptionsResult.Fail($"{PaymentsWebhookOptions.SectionName}:SigningSecret is required.");
        }

        return Encoding.UTF8.GetByteCount(options.SigningSecret) < PaymentsWebhookOptions.MinimumSigningSecretBytes
            ? ValidateOptionsResult.Fail(
                $"{PaymentsWebhookOptions.SectionName}:SigningSecret must be at least {PaymentsWebhookOptions.MinimumSigningSecretBytes} bytes in UTF-8.")
            : ValidateOptionsResult.Success;
    }
}
