namespace Slotify.Payments.Domain;

public enum BookingOutcome
{
    Confirmed,
    AlreadyConfirmed,
    TooLate,
    NotPending,
}
