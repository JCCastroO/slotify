using OperationResult;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class ReservationTransitionTests
{
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAt = new(2030, 5, 1, 9, 15, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.NewGuid();

    private static Reservation NewReservation(ReservationStatus status, DateTimeOffset? expiresAt = null)
    {
        var reservation = Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Start,
            new BookedService("Haircut", 45, 5000, "BRL"),
            ExpiresAt.AddMinutes(-15));
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(reservation, status);
        typeof(Reservation).GetProperty(nameof(Reservation.ExpiresAt))!.SetValue(reservation, expiresAt ?? (status == ReservationStatus.Pending ? ExpiresAt : null));
        return reservation;
    }

    private static void AssertRejected(BookingException expected, Result result, Reservation reservation, ReservationStatus status)
    {
        Assert.False(result.IsSuccess);
        Assert.Same(expected, result.Exception);
        Assert.Equal(status, reservation.Status);
        Assert.Equal(1, reservation.Version);
    }

    [Fact]
    public void A_new_free_booking_is_confirmed_and_has_no_expiry()
    {
        var reservation = Reservation.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Start, new BookedService("Cut", 30, 0, "BRL"), ExpiresAt);

        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.Null(reservation.ExpiresAt);
    }

    [Fact]
    public void Confirm_moves_pending_to_confirmed_increments_the_version_and_keeps_expires_at()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Confirm(ExpiresAt.AddMinutes(-1));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.Equal(2, reservation.Version);
        Assert.Equal(ExpiresAt, reservation.ExpiresAt);
    }

    [Fact]
    public void Confirm_accepts_a_payment_exactly_at_expires_at()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        Assert.True(reservation.Confirm(ExpiresAt).IsSuccess);
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
    }

    [Fact]
    public void Confirm_refuses_a_payment_after_expires_at_and_leaves_the_booking_unchanged()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Confirm(ExpiresAt.AddTicks(1));

        AssertRejected(BookingErrors.PaymentTooLate, result, reservation, ReservationStatus.Pending);
    }

    [Theory]
    [InlineData(ReservationStatus.Confirmed)]
    [InlineData(ReservationStatus.Cancelled)]
    [InlineData(ReservationStatus.Expired)]
    public void Confirm_is_refused_from_every_status_but_pending(ReservationStatus status)
    {
        var reservation = NewReservation(status);

        var result = reservation.Confirm(ExpiresAt.AddMinutes(-5));

        AssertRejected(BookingErrors.BookingNotActive, result, reservation, status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(600)]
    public void Expire_moves_pending_to_expired_at_or_after_expires_at_and_increments_the_version(int secondsAfter)
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Expire(ExpiresAt.AddSeconds(secondsAfter));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Expired, reservation.Status);
        Assert.Equal(2, reservation.Version);
        Assert.Equal(ExpiresAt, reservation.ExpiresAt);
        Assert.Null(reservation.CancelledAt);
    }

    [Fact]
    public void Expire_before_expires_at_is_refused_and_leaves_the_booking_unchanged()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Expire(ExpiresAt.AddTicks(-1));

        AssertRejected(BookingErrors.BookingNotExpired, result, reservation, ReservationStatus.Pending);
    }

    [Theory]
    [InlineData(ReservationStatus.Confirmed)]
    [InlineData(ReservationStatus.Cancelled)]
    [InlineData(ReservationStatus.Expired)]
    public void Expire_is_refused_from_every_status_but_pending(ReservationStatus status)
    {
        var reservation = NewReservation(status);

        var result = reservation.Expire(ExpiresAt.AddDays(1));

        AssertRejected(BookingErrors.BookingNotActive, result, reservation, status);
    }

    [Theory]
    [InlineData(BookingActor.Client)]
    [InlineData(BookingActor.Owner)]
    public void Cancel_of_a_pending_booking_skips_the_two_hour_rule_and_increments_the_version(BookingActor actor)
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Cancel(Actor, actor, Start.AddMinutes(-1));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, reservation.Status);
        Assert.Equal(2, reservation.Version);
        Assert.Equal(ExpiresAt, reservation.ExpiresAt);
    }

    [Fact]
    public void Cancel_of_a_confirmed_booking_keeps_the_two_hour_rule_for_the_client()
    {
        var reservation = NewReservation(ReservationStatus.Confirmed);

        var result = reservation.Cancel(Actor, BookingActor.Client, Start.AddMinutes(-1));

        AssertRejected(BookingErrors.ChangeWindowClosed, result, reservation, ReservationStatus.Confirmed);
    }

    [Fact]
    public void Cancel_of_an_expired_booking_is_refused()
    {
        var reservation = NewReservation(ReservationStatus.Expired);

        var result = reservation.Cancel(Actor, BookingActor.Owner, Start.AddDays(-1));

        AssertRejected(BookingErrors.BookingNotActive, result, reservation, ReservationStatus.Expired);
    }

    [Theory]
    [InlineData(ReservationStatus.Pending)]
    [InlineData(ReservationStatus.Cancelled)]
    [InlineData(ReservationStatus.Expired)]
    public void Reschedule_of_a_booking_that_is_not_confirmed_is_booking_not_active(ReservationStatus status)
    {
        var reservation = NewReservation(status);

        var result = reservation.Reschedule(BookingActor.Owner, Start.AddDays(1), null, Start.AddDays(-2));

        AssertRejected(BookingErrors.BookingNotActive, result, reservation, status);
        Assert.Equal(Start, reservation.StartsAt);
    }

    [Fact]
    public void The_expiry_errors_are_conflicts()
    {
        Assert.Equal("conflict", BookingErrors.PaymentTooLate.Category);
        Assert.Equal("conflict", BookingErrors.BookingNotExpired.Category);
    }
}
