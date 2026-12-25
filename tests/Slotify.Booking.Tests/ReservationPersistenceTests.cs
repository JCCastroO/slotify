using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class ReservationPersistenceTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Start = new(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3));
    private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.FromHours(2));

    private static BookingDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static Reservation NewReservation(Guid? professionalId = null, DateTimeOffset? startsAt = null, int minutes = 45) =>
        Reservation.Create(
            Guid.NewGuid(),
            professionalId ?? Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            startsAt ?? Start,
            new BookedService("Haircut", minutes, 5000, "BRL"),
            CreatedAt);

    private static async Task<Reservation> SaveAsync(string connectionString, Reservation reservation, ReservationStatus? status = null)
    {
        await using var context = NewContext(connectionString);
        new ReservationRepository(context).Add(reservation);
        await context.SaveChangesAsync();
        if (status is not null)
        {
            await Execute(connectionString, $"UPDATE booking.bookings SET status = '{status.ToString()!.ToLowerInvariant()}'{StatusColumns(status)} WHERE id = '{reservation.Id}'");
        }

        return reservation;
    }

    [Fact]
    public async Task Reservation_maps_to_booking_bookings_with_the_spec_columns_and_currency()
    {
        var connectionString = await MigratedAsync();

        var columns = await Strings(
            connectionString,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'booking' AND table_name = 'bookings' ORDER BY ordinal_position");

        Assert.Equal(
            ["id", "business_id", "professional_id", "service_id", "client_id", "starts_at", "ends_at", "service_name",
             "duration_minutes", "price_in_cents", "currency", "status", "version", "created_at", "cancelled_at", "cancelled_by", "expires_at"],
            columns);
    }

    [Fact]
    public async Task Migration_creates_the_indexes_and_the_exclusion_index_without_foreign_keys()
    {
        var connectionString = await MigratedAsync();

        var indexes = await Strings(connectionString, "SELECT indexname FROM pg_indexes WHERE schemaname = 'booking' AND tablename = 'bookings' ORDER BY indexname");

        Assert.Equal(
            ["ex_bookings_no_overlap", "ix_bookings_business_id_starts_at", "ix_bookings_client_id_starts_at", "ix_bookings_pending_expires_at", "ix_bookings_professional_id_starts_at", "pk_bookings"],
            indexes);
        Assert.Equal(0L, await Scalar<long>(connectionString, "SELECT count(*) FROM pg_constraint WHERE conrelid = 'booking.bookings'::regclass AND contype = 'f'"));
    }

    [Fact]
    public async Task Timestamps_round_trip_as_utc_timestamptz()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        await using var context = NewContext(connectionString);
        var loaded = await new ReservationRepository(context).GetByIdAsync(saved.Id, default);

        Assert.NotNull(loaded);
        Assert.Equal(TimeSpan.Zero, loaded.StartsAt.Offset);
        Assert.Equal(Start.UtcDateTime, loaded.StartsAt.UtcDateTime);
        Assert.Equal(Start.AddMinutes(45).UtcDateTime, loaded.EndsAt.UtcDateTime);
        Assert.Equal(CreatedAt.UtcDateTime, loaded.CreatedAt.UtcDateTime);
        Assert.Equal("Haircut", loaded.ServiceName);
        Assert.Equal("BRL", loaded.Currency);
        Assert.Equal(ReservationStatus.Pending, loaded.Status);
        Assert.Equal(CreatedAt.AddMinutes(15).UtcDateTime, loaded.ExpiresAt!.Value.UtcDateTime);
        Assert.Equal(1, loaded.Version);
        Assert.Equal(
            "timestamp with time zone",
            await Scalar<string>(connectionString, "SELECT data_type FROM information_schema.columns WHERE table_schema = 'booking' AND table_name = 'bookings' AND column_name = 'starts_at'"));
        Assert.Equal(
            "pending",
            await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{saved.Id}'"));
    }

    [Fact]
    public async Task Version_is_a_concurrency_token_so_a_stale_update_fails()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());
        await using var first = NewContext(connectionString);
        await using var second = NewContext(connectionString);
        var a = await new ReservationRepository(first).GetForUpdateAsync(saved.Id, default);
        var b = await new ReservationRepository(second).GetForUpdateAsync(saved.Id, default);

        Assert.True(a!.Cancel(Guid.NewGuid(), BookingActor.Owner, CreatedAt).IsSuccess);
        await first.SaveChangesAsync();
        Assert.True(b!.Cancel(Guid.NewGuid(), BookingActor.Owner, CreatedAt).IsSuccess);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{saved.Id}'"));
        Assert.Equal("cancelled", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{saved.Id}'"));
    }

    [Fact]
    public async Task Cancelled_at_and_cancelled_by_round_trip_and_the_version_is_incremented()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());
        var cancelledBy = Guid.NewGuid();
        var now = CreatedAt.AddHours(1);
        await using (var context = NewContext(connectionString))
        {
            var tracked = await new ReservationRepository(context).GetForUpdateAsync(saved.Id, default);
            Assert.True(tracked!.Cancel(cancelledBy, BookingActor.Owner, now).IsSuccess);
            await context.SaveChangesAsync();
        }

        await using var reading = NewContext(connectionString);
        var loaded = await new ReservationRepository(reading).GetByIdAsync(saved.Id, default);

        Assert.Equal(ReservationStatus.Cancelled, loaded!.Status);
        Assert.Equal(2, loaded.Version);
        Assert.Equal(cancelledBy, loaded.CancelledBy);
        Assert.Equal(now.UtcDateTime, loaded.CancelledAt!.Value.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, loaded.CancelledAt.Value.Offset);
        Assert.Equal(
            "uuid",
            await Scalar<string>(connectionString, "SELECT data_type FROM information_schema.columns WHERE table_schema = 'booking' AND table_name = 'bookings' AND column_name = 'cancelled_by'"));
        Assert.Equal(
            "timestamp with time zone",
            await Scalar<string>(connectionString, "SELECT data_type FROM information_schema.columns WHERE table_schema = 'booking' AND table_name = 'bookings' AND column_name = 'cancelled_at'"));
    }

    [Fact]
    public async Task A_confirmed_booking_loads_with_null_cancellation_columns()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        await using var context = NewContext(connectionString);
        var loaded = await new ReservationRepository(context).GetByIdAsync(saved.Id, default);

        Assert.Null(loaded!.CancelledAt);
        Assert.Null(loaded.CancelledBy);
    }

    [Theory]
    [InlineData("status = 'cancelled'")]
    [InlineData("cancelled_at = now()")]
    [InlineData("cancelled_by = gen_random_uuid()")]
    [InlineData("cancelled_at = now(), cancelled_by = gen_random_uuid()")]
    public async Task Cancellation_check_rejects_a_status_and_columns_that_disagree(string assignment)
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connectionString, $"UPDATE booking.bookings SET {assignment} WHERE id = '{saved.Id}'"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal("ck_bookings_cancellation", exception.ConstraintName);
    }

    [Theory]
    [InlineData("cancelled_at = NULL")]
    [InlineData("cancelled_by = NULL")]
    public async Task Cancellation_check_rejects_a_cancelled_row_that_loses_its_columns(string assignment)
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation(), ReservationStatus.Cancelled);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connectionString, $"UPDATE booking.bookings SET {assignment} WHERE id = '{saved.Id}'"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal("ck_bookings_cancellation", exception.ConstraintName);
    }

    private static string StatusColumns(ReservationStatus? status) => status switch
    {
        ReservationStatus.Cancelled => $", cancelled_at = now(), cancelled_by = '{Guid.NewGuid()}'",
        ReservationStatus.Pending => ", expires_at = now() + interval '15 minutes'",
        _ => string.Empty,
    };


    private static Reservation WithExpiry(Reservation reservation, ReservationStatus status, DateTimeOffset? expiresAt)
    {
        typeof(Reservation).GetProperty(nameof(Reservation.Status))!.SetValue(reservation, status);
        typeof(Reservation).GetProperty(nameof(Reservation.ExpiresAt))!.SetValue(reservation, expiresAt);
        return reservation;
    }

    [Fact]
    public async Task Pending_booking_round_trips_expires_at_as_utc_and_confirm_keeps_it_with_the_version_incremented()
    {
        var connectionString = await MigratedAsync();
        var expiresAt = CreatedAt.AddMinutes(15).ToUniversalTime();
        var pending = WithExpiry(NewReservation(), ReservationStatus.Pending, expiresAt);
        await using (var context = NewContext(connectionString))
        {
            new ReservationRepository(context).Add(pending);
            await context.SaveChangesAsync();
        }

        await using (var context = NewContext(connectionString))
        {
            var tracked = await new ReservationRepository(context).GetForUpdateAsync(pending.Id, default);
            Assert.Equal(expiresAt.UtcDateTime, tracked!.ExpiresAt!.Value.UtcDateTime);
            Assert.Equal(TimeSpan.Zero, tracked.ExpiresAt.Value.Offset);
            Assert.True(tracked.Confirm(expiresAt).IsSuccess);
            await context.SaveChangesAsync();
        }

        Assert.Equal("confirmed", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{pending.Id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{pending.Id}'"));
        Assert.Equal(1L, await Scalar<long>(connectionString, $"SELECT count(*) FROM booking.bookings WHERE id = '{pending.Id}' AND expires_at IS NOT NULL"));
    }

    [Fact]
    public async Task Expiring_a_pending_booking_is_persisted_with_the_version_incremented()
    {
        var connectionString = await MigratedAsync();
        var expiresAt = CreatedAt.AddMinutes(15).ToUniversalTime();
        var pending = WithExpiry(NewReservation(), ReservationStatus.Pending, expiresAt);
        await using (var context = NewContext(connectionString))
        {
            new ReservationRepository(context).Add(pending);
            await context.SaveChangesAsync();
        }

        await using (var context = NewContext(connectionString))
        {
            var tracked = await new ReservationRepository(context).GetForUpdateAsync(pending.Id, default);
            Assert.True(tracked!.Expire(expiresAt).IsSuccess);
            await context.SaveChangesAsync();
        }

        Assert.Equal("expired", await Scalar<string>(connectionString, $"SELECT status FROM booking.bookings WHERE id = '{pending.Id}'"));
        Assert.Equal(2, await Scalar<int>(connectionString, $"SELECT version FROM booking.bookings WHERE id = '{pending.Id}'"));
    }

    [Fact]
    public async Task Check_rejects_a_pending_booking_without_expires_at_and_allows_a_confirmed_one_with_it()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        await Execute(connectionString, $"UPDATE booking.bookings SET expires_at = now() WHERE id = '{saved.Id}'");
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connectionString, $"UPDATE booking.bookings SET status = 'pending', expires_at = NULL WHERE id = '{saved.Id}'"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal("ck_bookings_expires_at", exception.ConstraintName);
    }

    [Fact]
    public async Task Pending_expires_at_index_is_partial_on_pending_rows()
    {
        var connectionString = await MigratedAsync();

        var definition = await Scalar<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'booking' AND indexname = 'ix_bookings_pending_expires_at'");

        Assert.Contains("(expires_at)", definition);
        Assert.Contains("WHERE (status = 'pending'::text)", definition);
    }

    [Fact]
    public async Task Rows_that_exist_before_the_expires_at_migration_remain_valid_and_confirmed_or_cancelled()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        const string before = "20261225182107_AddBookingCancellation";
        await using (var context = NewContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(before);
        }

        var professional = Guid.NewGuid();
        await Execute(connectionString, InsertBefore(professional, Start, "confirmed", cancelled: false));
        await Execute(connectionString, InsertBefore(professional, Start.AddHours(2), "cancelled", cancelled: true));

        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync();
        }

        Assert.Equal(2L, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings WHERE expires_at IS NULL AND status IN ('confirmed', 'cancelled')"));
        await using var reading = NewContext(connectionString);
        var all = await reading.Set<Reservation>().ToListAsync();
        Assert.All(all, reservation => Assert.Null(reservation.ExpiresAt));
        Assert.Equal(2, all.Count);
    }

    private static string InsertBefore(Guid professional, DateTimeOffset start, string status, bool cancelled) =>
        $"""
        INSERT INTO booking.bookings
          (id, business_id, professional_id, service_id, client_id, starts_at, ends_at, service_name, duration_minutes,
           price_in_cents, currency, status, version, created_at, cancelled_at, cancelled_by)
        VALUES
          ('{Guid.NewGuid()}', '{Guid.NewGuid()}', '{professional}', '{Guid.NewGuid()}', '{Guid.NewGuid()}',
           '{start.UtcDateTime:O}', '{start.AddMinutes(45).UtcDateTime:O}', 'Cut', 45, 5000, 'BRL', '{status}', 1, now(),
           {(cancelled ? "now()" : "NULL")}, {(cancelled ? $"'{Guid.NewGuid()}'" : "NULL")})
        """;

    [Theory]
    [InlineData("ends_at = starts_at", "ck_bookings_period")]
    [InlineData("ends_at = starts_at - interval '1 minute'", "ck_bookings_period")]
    [InlineData("status = 'archived'", "ck_bookings_status")]
    [InlineData("currency = 'USD'", "ck_bookings_currency")]
    public async Task Check_constraints_reject_invalid_rows(string assignment, string constraint)
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connectionString, $"UPDATE booking.bookings SET {assignment} WHERE id = '{saved.Id}'"));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal(constraint, exception.ConstraintName);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("confirmed")]
    [InlineData("cancelled")]
    [InlineData("expired")]
    public async Task Status_check_allows_all_four_values(string status)
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        await Execute(connectionString, $"UPDATE booking.bookings SET status = '{status}'{StatusColumns(Enum.Parse<ReservationStatus>(status, true))} WHERE id = '{saved.Id}'");

        await using var context = NewContext(connectionString);
        var loaded = await new ReservationRepository(context).GetByIdAsync(saved.Id, default);
        Assert.Equal(status, loaded!.Status.ToString().ToLowerInvariant());
    }

    [Fact]
    public void Active_statuses_are_pending_and_confirmed_from_one_domain_constant()
    {
        Assert.Equal([ReservationStatus.Pending, ReservationStatus.Confirmed], ReservationStatuses.Active);
    }

    [Fact]
    public async Task Busy_periods_use_a_half_open_overlap_and_only_active_statuses()
    {
        var connectionString = await MigratedAsync();
        var professional = Guid.NewGuid();
        var from = Start;
        var to = Start.AddHours(2);
        var inside = await SaveAsync(connectionString, NewReservation(professional, from.AddMinutes(30)));
        var pending = await SaveAsync(connectionString, NewReservation(professional, from.AddMinutes(75), 15), ReservationStatus.Pending);
        await SaveAsync(connectionString, NewReservation(professional, from.AddMinutes(90), 15), ReservationStatus.Cancelled);
        await SaveAsync(connectionString, NewReservation(professional, from.AddMinutes(90), 15), ReservationStatus.Expired);
        var straddlesFrom = await SaveAsync(connectionString, NewReservation(professional, from.AddMinutes(-30)));
        var straddlesTo = await SaveAsync(connectionString, NewReservation(professional, to.AddMinutes(-15), 15));
        await SaveAsync(connectionString, NewReservation(professional, to));
        await SaveAsync(connectionString, NewReservation(Guid.NewGuid(), from.AddMinutes(30)));

        await using var context = NewContext(connectionString);
        var periods = await new ReservationRepository(context).ListBusyPeriodsAsync([professional], from, to, Epoch, default);

        Assert.Equal(
            [straddlesFrom.StartsAt, inside.StartsAt, pending.StartsAt, straddlesTo.StartsAt],
            periods.Select(period => period.Start));
        Assert.All(periods, period => Assert.Equal(professional, period.ProfessionalId));
        Assert.Equal(inside.EndsAt, periods[1].End);
    }

    [Fact]
    public async Task A_booking_that_ends_exactly_when_the_window_starts_is_not_busy()
    {
        var connectionString = await MigratedAsync();
        var professional = Guid.NewGuid();
        await SaveAsync(connectionString, NewReservation(professional, Start.AddMinutes(-45)));

        await using var context = NewContext(connectionString);
        var periods = await new ReservationRepository(context).ListBusyPeriodsAsync([professional], Start, Start.AddHours(2), Epoch, default);

        Assert.Empty(periods);
    }

    [Fact]
    public async Task Busy_periods_cover_several_professionals_and_none_when_the_list_is_empty()
    {
        var connectionString = await MigratedAsync();
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        await SaveAsync(connectionString, NewReservation(one));
        await SaveAsync(connectionString, NewReservation(two));
        await SaveAsync(connectionString, NewReservation());

        await using var context = NewContext(connectionString);
        var repository = new ReservationRepository(context);

        var periods = await repository.ListBusyPeriodsAsync([one, two], Start.AddHours(-1), Start.AddHours(1), Epoch, default);
        var none = await repository.ListBusyPeriodsAsync([], Start.AddHours(-1), Start.AddHours(1), Epoch, default);

        Assert.Equal(new[] { one, two }.Order(), periods.Select(period => period.ProfessionalId).Order());
        Assert.Empty(none);
    }

    [Fact]
    public async Task GetForUpdate_returns_a_tracked_row_and_null_for_a_missing_id()
    {
        var connectionString = await MigratedAsync();
        var saved = await SaveAsync(connectionString, NewReservation());

        await using var context = NewContext(connectionString);
        var repository = new ReservationRepository(context);

        Assert.NotNull(await repository.GetForUpdateAsync(saved.Id, default));
        Assert.Null(await repository.GetForUpdateAsync(Guid.NewGuid(), default));
        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid(), default));
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<List<string>> Strings(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
