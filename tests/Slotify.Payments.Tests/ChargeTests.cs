using Slotify.Payments.Domain;

namespace Slotify.Payments.Tests;

public class ChargeTests
{
    private const string Txid = "0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PaidAt = Now.AddMinutes(5);

    private static Charge NewCharge(int amount = 1501)
    {
        Assert.True(Charge.Create(Guid.NewGuid(), Txid, "pix-code", amount, Now.AddMinutes(15), Now).TryGetValue(out var charge));
        return charge!;
    }

    [Fact]
    public void A_new_charge_is_pending_at_version_one_without_paid_at()
    {
        var charge = NewCharge();

        Assert.Equal(ChargeStatus.Pending, charge.Status);
        Assert.Equal(1, charge.Version);
        Assert.Null(charge.PaidAt);
        Assert.NotEqual(Guid.Empty, charge.Id);
        Assert.Equal(1501, charge.AmountInCents);
        Assert.Equal(Now.AddMinutes(15), charge.ExpiresAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_zero_or_negative_amount_creates_no_charge(int amount)
    {
        var result = Charge.Create(Guid.NewGuid(), Txid, "pix-code", amount, Now.AddMinutes(15), Now);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void A_free_booking_has_no_deposit_and_so_no_charge()
    {
        var result = Charge.Create(Guid.NewGuid(), Txid, "pix-code", DepositCalculator.For(0), Now.AddMinutes(15), Now);

        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    public void An_invalid_txid_is_rejected(string txid) =>
        Assert.Throws<ArgumentException>(() => { _ = Charge.Create(Guid.NewGuid(), txid, "pix-code", 100, Now, Now); });

    [Fact]
    public void An_empty_booking_id_is_rejected() =>
        Assert.Throws<ArgumentException>(() => { _ = Charge.Create(Guid.Empty, Txid, "pix-code", 100, Now, Now); });

    [Theory]
    [InlineData(BookingOutcome.Confirmed)]
    [InlineData(BookingOutcome.AlreadyConfirmed)]
    public void Pending_with_confirmed_booking_becomes_paid(BookingOutcome outcome)
    {
        var charge = NewCharge();

        Assert.True(charge.ApplyPayment(PaidAt, outcome));

        Assert.Equal(ChargeStatus.Paid, charge.Status);
        Assert.Equal(PaidAt, charge.PaidAt);
        Assert.Equal(2, charge.Version);
    }

    [Theory]
    [InlineData(BookingOutcome.TooLate)]
    [InlineData(BookingOutcome.NotPending)]
    public void Pending_with_a_booking_that_cannot_confirm_becomes_refunded(BookingOutcome outcome)
    {
        var charge = NewCharge();

        Assert.True(charge.ApplyPayment(PaidAt, outcome));

        Assert.Equal(ChargeStatus.Refunded, charge.Status);
        Assert.Equal(PaidAt, charge.PaidAt);
        Assert.Equal(2, charge.Version);
    }

    [Fact]
    public void Amount_matching_compares_with_the_charge_amount()
    {
        var charge = NewCharge();

        Assert.True(charge.AmountMatches(1501));
        Assert.False(charge.AmountMatches(1500));
    }

    [Fact]
    public void A_different_amount_becomes_amount_mismatch_without_paid_at()
    {
        var charge = NewCharge();

        Assert.True(charge.ApplyAmountMismatch());

        Assert.Equal(ChargeStatus.AmountMismatch, charge.Status);
        Assert.Null(charge.PaidAt);
        Assert.Equal(2, charge.Version);
    }

    [Fact]
    public void A_repeated_mismatch_changes_nothing()
    {
        var charge = NewCharge();
        charge.ApplyAmountMismatch();

        Assert.False(charge.ApplyAmountMismatch());

        Assert.Equal(2, charge.Version);
    }

    [Theory]
    [InlineData(BookingOutcome.Confirmed, ChargeStatus.Paid)]
    [InlineData(BookingOutcome.AlreadyConfirmed, ChargeStatus.Paid)]
    [InlineData(BookingOutcome.TooLate, ChargeStatus.Refunded)]
    [InlineData(BookingOutcome.NotPending, ChargeStatus.Refunded)]
    public void Amount_mismatch_followed_by_the_right_amount_settles(BookingOutcome outcome, ChargeStatus expected)
    {
        var charge = NewCharge();
        charge.ApplyAmountMismatch();

        Assert.True(charge.ApplyPayment(PaidAt, outcome));

        Assert.Equal(expected, charge.Status);
        Assert.Equal(PaidAt, charge.PaidAt);
        Assert.Equal(3, charge.Version);
    }

    [Theory]
    [InlineData(BookingOutcome.Confirmed)]
    [InlineData(BookingOutcome.TooLate)]
    public void Paid_and_refunded_charges_ignore_further_events(BookingOutcome first)
    {
        var charge = NewCharge();
        charge.ApplyPayment(PaidAt, first);
        var status = charge.Status;

        Assert.False(charge.ApplyPayment(PaidAt.AddMinutes(1), BookingOutcome.Confirmed));
        Assert.False(charge.ApplyPayment(PaidAt.AddMinutes(1), BookingOutcome.TooLate));
        Assert.False(charge.ApplyAmountMismatch());

        Assert.Equal(status, charge.Status);
        Assert.Equal(PaidAt, charge.PaidAt);
        Assert.Equal(2, charge.Version);
    }

    [Fact]
    public void A_paid_charge_is_refunded_after_the_booking_is_cancelled_and_keeps_paid_at()
    {
        var charge = NewCharge();
        charge.ApplyPayment(PaidAt, BookingOutcome.Confirmed);

        Assert.True(charge.RefundAfterCancellation());

        Assert.Equal(ChargeStatus.Refunded, charge.Status);
        Assert.Equal(PaidAt, charge.PaidAt);
        Assert.Equal(3, charge.Version);
    }

    [Fact]
    public void Refunded_is_final()
    {
        var charge = NewCharge();
        charge.ApplyPayment(PaidAt, BookingOutcome.TooLate);

        Assert.False(charge.RefundAfterCancellation());

        Assert.Equal(ChargeStatus.Refunded, charge.Status);
        Assert.Equal(2, charge.Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cancellation_does_not_refund_a_charge_that_was_never_paid(bool mismatch)
    {
        var charge = NewCharge();
        if (mismatch)
        {
            charge.ApplyAmountMismatch();
        }

        var status = charge.Status;

        Assert.False(charge.RefundAfterCancellation());

        Assert.Equal(status, charge.Status);
        Assert.Null(charge.PaidAt);
    }

    [Theory]
    [InlineData(BookingOutcome.Confirmed)]
    [InlineData(BookingOutcome.NotPending)]
    public void Paid_at_is_set_exactly_when_the_charge_is_paid_or_refunded(BookingOutcome outcome)
    {
        var charge = NewCharge();
        Assert.Null(charge.PaidAt);

        charge.ApplyPayment(PaidAt, outcome);

        Assert.True(charge.Status is ChargeStatus.Paid or ChargeStatus.Refunded);
        Assert.NotNull(charge.PaidAt);
    }
}
