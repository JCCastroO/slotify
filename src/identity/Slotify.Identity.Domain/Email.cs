using System.Net.Mail;
using OperationResult;

namespace Slotify.Identity.Domain;

public sealed record Email
{
    public const int MaxLength = 254;

    private Email(string value) => Value = value;

    public string Value { get; }

    public static Result<Email> Create(string? input)
    {
        var value = input?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value))
        {
            return Result.Error<Email>(IdentityErrors.EmailInvalid);
        }

        if (value.Length > MaxLength)
        {
            return Result.Error<Email>(IdentityErrors.EmailTooLong);
        }

        return IsValid(value)
            ? Result.Success(new Email(value))
            : Result.Error<Email>(IdentityErrors.EmailInvalid);
    }

    public override string ToString() => Value;

    private static bool IsValid(string value) =>
        MailAddress.TryCreate(value, out var address)
        && address.Address == value
        && string.IsNullOrEmpty(address.DisplayName)
        && !value.Any(char.IsWhiteSpace)
        && value.Count(c => c == '@') == 1
        && address.Host.Contains('.');
}
