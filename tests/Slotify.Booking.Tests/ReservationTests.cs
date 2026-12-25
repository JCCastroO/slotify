using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class ReservationTests
{
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3));
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2030, 5, 2, 9, 0, 0, TimeSpan.FromHours(2));
    private static readonly Guid Actor = Guid.NewGuid();

    private static Reservation NewReservation() =>
        Reservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Start,
            new BookedService("Haircut", 45, 5000, "BRL"),
            CreatedAt);

    private static Reservation WithStatus(ReservationStatus status)
    {
        var reservation = NewReservation();
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(reservation, status);
        return reservation;
    }

    [Fact]
    public void Create_copies_the_service_and_computes_the_end()
    {
        var reservation = NewReservation();

        Assert.Equal("Haircut", reservation.ServiceName);
        Assert.Equal(45, reservation.DurationMinutes);
        Assert.Equal(5000, reservation.PriceInCents);
        Assert.Equal("BRL", reservation.Currency);
        Assert.Equal(Start.AddMinutes(45), reservation.EndsAt);
        Assert.Equal(ReservationStatus.Pending, reservation.Status);
        Assert.Equal(CreatedAt.AddMinutes(15), reservation.ExpiresAt);
        Assert.Equal(1, reservation.Version);
        Assert.Equal(CreatedAt, reservation.CreatedAt);
        Assert.Null(reservation.CancelledAt);
        Assert.Null(reservation.CancelledBy);
        Assert.Equal(7, reservation.Id.Version);
    }

    [Fact]
    public void Create_normalizes_instants_to_utc()
    {
        var reservation = NewReservation();

        Assert.Equal(TimeSpan.Zero, reservation.StartsAt.Offset);
        Assert.Equal(TimeSpan.Zero, reservation.EndsAt.Offset);
        Assert.Equal(TimeSpan.Zero, reservation.CreatedAt.Offset);
        Assert.Equal(Start, reservation.StartsAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Create_rejects_an_empty_id(int index)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        ids[index] = Guid.Empty;

        Assert.Throws<ArgumentException>(() => Reservation.Create(
            ids[0], ids[1], ids[2], ids[3], Start, new BookedService("Haircut", 45, 5000, "BRL"), CreatedAt));
    }

    [Fact]
    public void Cancel_rejects_an_empty_actor()
    {
        var reservation = NewReservation();

        Assert.Throws<ArgumentException>(() =>
        {
            reservation.Cancel(Guid.Empty, BookingActor.Client, Now);
        });
    }

    [Theory]
    [InlineData(ReservationStatus.Confirmed, true, ReservationStatus.Cancelled, 2)]
    [InlineData(ReservationStatus.Cancelled, true, ReservationStatus.Cancelled, 1)]
    [InlineData(ReservationStatus.Expired, false, ReservationStatus.Expired, 1)]
    public void Cancel_follows_the_transition_table(
        ReservationStatus from, bool succeeds, ReservationStatus to, int version)
    {
        var reservation = WithStatus(from);

        var result = reservation.Cancel(Actor, BookingActor.Client, Now);

        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal(to, reservation.Status);
        Assert.Equal(version, reservation.Version);
    }

    [Fact]
    public void Cancel_of_a_confirmed_reservation_records_who_and_when()
    {
        var reservation = NewReservation();

        reservation.Cancel(Actor, BookingActor.Client, Now);

        Assert.Equal(Actor, reservation.CancelledBy);
        Assert.Equal(Now, reservation.CancelledAt);
        Assert.Equal(TimeSpan.Zero, reservation.CancelledAt!.Value.Offset);
    }

    [Fact]
    public void Cancel_of_a_cancelled_reservation_keeps_the_original_actor_and_version()
    {
        var reservation = NewReservation();
        reservation.Cancel(Actor, BookingActor.Client, Now);

        var result = reservation.Cancel(Guid.NewGuid(), BookingActor.Client, Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Actor, reservation.CancelledBy);
        Assert.Equal(Now, reservation.CancelledAt);
        Assert.Equal(2, reservation.Version);
    }

    [Fact]
    public void Cancel_of_an_expired_reservation_fails_and_leaves_it_unchanged()
    {
        var reservation = WithStatus(ReservationStatus.Expired);

        var result = reservation.Cancel(Actor, BookingActor.Client, Now);

        var error = Assert.IsType<BookingException>(result.Exception);
        Assert.Same(BookingErrors.BookingNotActive, error);
        Assert.Equal("booking.conflict.booking_not_active", error.Code);
        Assert.Null(reservation.CancelledAt);
        Assert.Null(reservation.CancelledBy);
        Assert.Equal(1, reservation.Version);
    }
}
