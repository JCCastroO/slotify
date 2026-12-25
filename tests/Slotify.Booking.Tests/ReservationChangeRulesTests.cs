using OperationResult;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class ReservationChangeRulesTests
{
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Actor = Guid.NewGuid();

    private static Reservation NewReservation(ReservationStatus status = ReservationStatus.Confirmed)
    {
        var reservation = Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Start,
            new BookedService("Haircut", 45, 5000, "BRL"),
            CreatedAt);
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(reservation, status);
        return reservation;
    }

    private static void AssertError(BookingException expected, Result result)
    {
        Assert.False(result.IsSuccess);
        Assert.Same(expected, result.Exception);
    }

    [Fact]
    public void Client_cancels_at_exactly_two_hours_before()
    {
        var reservation = NewReservation();

        var result = reservation.Cancel(Actor, BookingActor.Client, Start.AddHours(-2));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, reservation.Status);
    }

    [Fact]
    public void Client_cancel_at_one_hour_59_minutes_59_seconds_before_is_refused_and_leaves_the_booking_unchanged()
    {
        var reservation = NewReservation();

        var result = reservation.Cancel(Actor, BookingActor.Client, Start.AddHours(-2).AddSeconds(1));

        AssertError(BookingErrors.ChangeWindowClosed, result);
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.Null(reservation.CancelledAt);
        Assert.Null(reservation.CancelledBy);
        Assert.Equal(1, reservation.Version);
    }

    [Fact]
    public void Owner_cancels_thirty_minutes_before_while_the_client_cannot()
    {
        var now = Start.AddMinutes(-30);
        var byClient = NewReservation();
        var byOwner = NewReservation();

        var clientResult = byClient.Cancel(Actor, BookingActor.Client, now);
        var ownerResult = byOwner.Cancel(Actor, BookingActor.Owner, now);

        AssertError(BookingErrors.ChangeWindowClosed, clientResult);
        Assert.True(ownerResult.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, byOwner.Status);
        Assert.Equal(Actor, byOwner.CancelledBy);
    }

    [Theory]
    [InlineData(BookingActor.Client)]
    [InlineData(BookingActor.Owner)]
    public void Cancel_at_exactly_the_start_or_after_is_already_started(BookingActor actor)
    {
        AssertError(BookingErrors.BookingAlreadyStarted, NewReservation().Cancel(Actor, actor, Start));
        AssertError(BookingErrors.BookingAlreadyStarted, NewReservation().Cancel(Actor, actor, Start.AddMinutes(10)));
    }

    [Fact]
    public void Cancel_of_a_cancelled_booking_is_a_no_op_even_after_the_start()
    {
        var reservation = NewReservation();
        reservation.Cancel(Actor, BookingActor.Owner, Start.AddHours(-5));

        var result = reservation.Cancel(Guid.NewGuid(), BookingActor.Client, Start.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Actor, reservation.CancelledBy);
        Assert.Equal(Start.AddHours(-5), reservation.CancelledAt);
        Assert.Equal(2, reservation.Version);
    }

    [Theory]
    [InlineData(BookingActor.Client)]
    [InlineData(BookingActor.Owner)]
    public void Cancel_of_an_expired_booking_is_not_active(BookingActor actor)
    {
        var reservation = NewReservation(ReservationStatus.Expired);

        AssertError(BookingErrors.BookingNotActive, reservation.Cancel(Actor, actor, Start.AddDays(-1)));
        Assert.Equal(ReservationStatus.Expired, reservation.Status);
    }

    [Fact]
    public void Pending_booking_is_cancelled_by_the_client_inside_the_two_hour_window()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        var result = reservation.Cancel(Actor, BookingActor.Client, Start.AddMinutes(-10));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Cancelled, reservation.Status);
    }

    [Fact]
    public void Pending_booking_that_has_started_cannot_be_cancelled()
    {
        var reservation = NewReservation(ReservationStatus.Pending);

        AssertError(BookingErrors.BookingAlreadyStarted, reservation.Cancel(Actor, BookingActor.Owner, Start));
    }

    [Fact]
    public void Reschedule_moves_the_start_and_end_and_keeps_the_rest()
    {
        var reservation = NewReservation();
        var id = reservation.Id;
        var professionalId = reservation.ProfessionalId;
        var newStart = Start.AddDays(1).ToOffset(TimeSpan.FromHours(-3));

        var result = reservation.Reschedule(BookingActor.Client, newStart, null, Start.AddDays(-1));

        Assert.True(result.IsSuccess);
        Assert.Equal(newStart, reservation.StartsAt);
        Assert.Equal(TimeSpan.Zero, reservation.StartsAt.Offset);
        Assert.Equal(newStart.AddMinutes(45), reservation.EndsAt);
        Assert.Equal(id, reservation.Id);
        Assert.Equal(professionalId, reservation.ProfessionalId);
        Assert.Equal(5000, reservation.PriceInCents);
        Assert.Equal(45, reservation.DurationMinutes);
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.Equal(2, reservation.Version);
    }

    [Fact]
    public void Reschedule_can_change_only_the_professional()
    {
        var reservation = NewReservation();
        var other = Guid.NewGuid();

        var result = reservation.Reschedule(BookingActor.Client, Start, other, Start.AddDays(-1));

        Assert.True(result.IsSuccess);
        Assert.Equal(other, reservation.ProfessionalId);
        Assert.Equal(Start, reservation.StartsAt);
        Assert.Equal(2, reservation.Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reschedule_to_the_same_time_and_professional_is_a_no_op(bool passCurrentProfessional)
    {
        var reservation = NewReservation();
        var professional = passCurrentProfessional ? reservation.ProfessionalId : (Guid?)null;

        var result = reservation.Reschedule(BookingActor.Client, Start.ToOffset(TimeSpan.FromHours(3)), professional, Start.AddMinutes(-5));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, reservation.Version);
        Assert.Equal(Start, reservation.StartsAt);
    }

    [Fact]
    public void Client_reschedules_at_exactly_two_hours_before_the_current_start()
    {
        var reservation = NewReservation();

        var result = reservation.Reschedule(BookingActor.Client, Start.AddHours(1), null, Start.AddHours(-2));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Client_reschedule_inside_the_window_is_refused_and_leaves_the_booking_unchanged()
    {
        var reservation = NewReservation();

        var result = reservation.Reschedule(BookingActor.Client, Start.AddHours(5), null, Start.AddHours(-2).AddSeconds(1));

        AssertError(BookingErrors.ChangeWindowClosed, result);
        Assert.Equal(Start, reservation.StartsAt);
        Assert.Equal(Start.AddMinutes(45), reservation.EndsAt);
        Assert.Equal(1, reservation.Version);
    }

    [Fact]
    public void Owner_reschedules_thirty_minutes_before_the_current_start()
    {
        var reservation = NewReservation();

        var result = reservation.Reschedule(BookingActor.Owner, Start.AddHours(3), null, Start.AddMinutes(-30));

        Assert.True(result.IsSuccess);
        Assert.Equal(Start.AddHours(3), reservation.StartsAt);
    }

    [Theory]
    [InlineData(BookingActor.Client)]
    [InlineData(BookingActor.Owner)]
    public void Reschedule_at_the_start_or_after_is_already_started(BookingActor actor)
    {
        AssertError(BookingErrors.BookingAlreadyStarted, NewReservation().Reschedule(actor, Start.AddDays(1), null, Start));
        AssertError(BookingErrors.BookingAlreadyStarted, NewReservation().Reschedule(actor, Start.AddDays(1), null, Start.AddMinutes(1)));
    }

    [Theory]
    [InlineData(ReservationStatus.Cancelled)]
    [InlineData(ReservationStatus.Expired)]
    [InlineData(ReservationStatus.Pending)]
    public void Only_a_confirmed_booking_can_be_rescheduled(ReservationStatus status)
    {
        var reservation = NewReservation(status);

        var result = reservation.Reschedule(BookingActor.Owner, Start.AddDays(1), null, Start.AddDays(-2));

        AssertError(BookingErrors.BookingNotActive, result);
        Assert.Equal(Start, reservation.StartsAt);
        Assert.Equal(1, reservation.Version);
    }

    [Fact]
    public void Reschedule_rejects_an_empty_professional_id()
    {
        var reservation = NewReservation();

        Assert.Throws<ArgumentException>(() =>
        {
            reservation.Reschedule(BookingActor.Client, Start.AddDays(1), Guid.Empty, Start.AddDays(-2));
        });
    }

    [Theory]
    [InlineData("booking.business.change_window_closed", "business")]
    [InlineData("booking.business.booking_already_started", "business")]
    [InlineData("booking.conflict.booking_not_active", "conflict")]
    public void Error_codes_have_the_category_that_maps_to_the_agreed_status(string code, string category)
    {
        var error = new[]
        {
            BookingErrors.ChangeWindowClosed,
            BookingErrors.BookingAlreadyStarted,
            BookingErrors.BookingNotActive,
        }.Single(e => e.Code == code);

        Assert.Equal(category, error.Category);
    }
}
