namespace Slotify.Payments.Domain;

public static class PaymentsErrors
{
    public static PaymentsException InvalidAmount { get; } = new(
        "payments.validation.invalid_amount",
        "The charge amount is not valid.",
        new Dictionary<string, string[]> { ["amountInCents"] = ["The charge amount must be greater than zero."] });

    public static PaymentsException ChargeAlreadyExists { get; } =
        new("payments.conflict.charge_already_exists", "A charge already exists for this booking.");

    public static PaymentsException InvalidRequest { get; } = new(
        "payments.validation.invalid_request",
        "The request is not valid.",
        new Dictionary<string, string[]> { ["bookingId"] = ["The booking id is not a valid GUID."] });

    public static PaymentsException InvalidWebhook { get; } = new(
        "payments.validation.invalid_request",
        "The request is not valid.",
        new Dictionary<string, string[]> { ["body"] = ["The webhook body has a missing or invalid field."] });

    public static PaymentsException InvalidSignature { get; } =
        new("payments.unauthorized.invalid_signature", "The request signature is not valid.");

    public static PaymentsException BookingNotFound { get; } =
        new("payments.not_found.booking", "The booking was not found.");

    public static PaymentsException ChargeNotFound { get; } =
        new("payments.not_found.charge", "The charge was not found.");

    public static PaymentsException BookingNotActive { get; } =
        new("payments.conflict.booking_not_active", "The booking is no longer pending, so it cannot receive a deposit.");
}
