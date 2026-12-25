namespace Slotify.Payments.Domain;

public enum ChargeStatus
{
    Pending,
    Paid,
    AmountMismatch,
    Refunded,
}
