using System.Text.RegularExpressions;
using OperationResult;

namespace Slotify.Payments.Domain;

public sealed partial class Charge
{
    public const int TxidLength = 32;

    public const int PixCodeMaxLength = 200;

    private Charge()
    {
        Txid = null!;
        PixCode = null!;
    }

    private Charge(
        Guid id,
        Guid bookingId,
        string txid,
        string pixCode,
        int amountInCents,
        DateTimeOffset expiresAt,
        DateTimeOffset createdAt)
    {
        Id = id;
        BookingId = bookingId;
        Txid = txid;
        PixCode = pixCode;
        AmountInCents = amountInCents;
        Status = ChargeStatus.Pending;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid BookingId { get; private set; }

    public string Txid { get; private set; }

    public string PixCode { get; private set; }

    public int AmountInCents { get; private set; }

    public ChargeStatus Status { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? PaidAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public int Version { get; private set; }

    public static Result<Charge> Create(
        Guid bookingId,
        string txid,
        string pixCode,
        int amountInCents,
        DateTimeOffset expiresAt,
        DateTimeOffset createdAt)
    {
        if (bookingId == Guid.Empty)
        {
            throw new ArgumentException("The id must not be empty.", nameof(bookingId));
        }

        ArgumentNullException.ThrowIfNull(txid);
        if (!TxidPattern().IsMatch(txid))
        {
            throw new ArgumentException("The txid must be 32 lower-case hexadecimal characters.", nameof(txid));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(pixCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixCode.Length, PixCodeMaxLength);

        if (amountInCents <= 0)
        {
            return Result.Error<Charge>(PaymentsErrors.InvalidAmount);
        }

        return Result.Success(new Charge(
            Guid.CreateVersion7(),
            bookingId,
            txid,
            pixCode,
            amountInCents,
            expiresAt.ToUniversalTime(),
            createdAt.ToUniversalTime()));
    }

    public bool AmountMatches(int amountInCents) => amountInCents == AmountInCents;

    public bool ApplyPayment(DateTimeOffset paidAt, BookingOutcome outcome)
    {
        if (IsSettled)
        {
            return false;
        }

        Status = outcome is BookingOutcome.Confirmed or BookingOutcome.AlreadyConfirmed
            ? ChargeStatus.Paid
            : ChargeStatus.Refunded;
        PaidAt = paidAt.ToUniversalTime();
        Version++;
        return true;
    }

    public bool ApplyAmountMismatch()
    {
        if (IsSettled || Status == ChargeStatus.AmountMismatch)
        {
            return false;
        }

        Status = ChargeStatus.AmountMismatch;
        Version++;
        return true;
    }

    public bool RefundAfterCancellation()
    {
        if (Status != ChargeStatus.Paid)
        {
            return false;
        }

        Status = ChargeStatus.Refunded;
        Version++;
        return true;
    }

    private bool IsSettled => Status is ChargeStatus.Paid or ChargeStatus.Refunded;

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex TxidPattern();
}
