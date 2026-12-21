namespace Slotify.Identity.Domain;

public sealed class IdentityException : Exception
{
    public const string CodeDataKey = "slotify.error.code";

    public const string FieldErrorsDataKey = "slotify.error.field_errors";

    public const string RetryAfterDataKey = "slotify.error.retry_after";

    public IdentityException(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null, TimeSpan? retryAfter = null)
        : base(message)
    {
        Code = code;
        Data[CodeDataKey] = code;
        if (fieldErrors is not null)
        {
            Data[FieldErrorsDataKey] = fieldErrors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        }

        if (retryAfter is not null)
        {
            Data[RetryAfterDataKey] = retryAfter.Value;
        }
    }

    public string Code { get; }

    public string Category => Code.Split('.')[1];
}
