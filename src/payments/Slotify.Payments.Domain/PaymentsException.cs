namespace Slotify.Payments.Domain;

public sealed class PaymentsException : Exception
{
    public const string CodeDataKey = "slotify.error.code";

    public const string FieldErrorsDataKey = "slotify.error.field_errors";

    public PaymentsException(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(message)
    {
        Code = code;
        Data[CodeDataKey] = code;
        if (fieldErrors is not null)
        {
            Data[FieldErrorsDataKey] = fieldErrors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        }
    }

    public string Code { get; }

    public string Category => Code.Split('.')[1];
}
