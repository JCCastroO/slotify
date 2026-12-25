namespace Slotify.Payments.Domain;

public static class PaymentsErrors
{
    public static PaymentsException InvalidAmount { get; } = new(
        "payments.validation.invalid_amount",
        "The charge amount is not valid.",
        new Dictionary<string, string[]> { ["amountInCents"] = ["The charge amount must be greater than zero."] });
}
