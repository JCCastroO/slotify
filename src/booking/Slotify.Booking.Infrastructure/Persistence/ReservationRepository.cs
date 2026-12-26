using Microsoft.EntityFrameworkCore;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Infrastructure.Persistence;

internal sealed class ReservationRepository(BookingDbContext context) : IReservationRepository
{
    public void Add(Reservation reservation) => context.Reservations.Add(reservation);

    public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Reservations.AsNoTracking().FirstOrDefaultAsync(reservation => reservation.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Reservation>> ListByClientAsync(
        Guid clientId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        return await context.Reservations
            .AsNoTracking()
            .Where(reservation => reservation.ClientId == clientId
                && reservation.StartsAt >= fromUtc
                && reservation.StartsAt < toUtc)
            .OrderBy(reservation => reservation.StartsAt)
            .ThenBy(reservation => reservation.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Reservation>> ListByBusinessAsync(
        Guid businessId,
        Guid? professionalId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        return await context.Reservations
            .AsNoTracking()
            .Where(reservation => reservation.BusinessId == businessId
                && (professionalId == null || reservation.ProfessionalId == professionalId)
                && reservation.StartsAt >= fromUtc
                && reservation.StartsAt < toUtc)
            .OrderBy(reservation => reservation.StartsAt)
            .ThenBy(reservation => reservation.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
        context.Reservations
            .FromSqlInterpolated($"SELECT * FROM booking.bookings WHERE id = {id} FOR NO KEY UPDATE")
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> HasActiveOverlapAsync(
        Guid professionalId,
        DateTimeOffset start,
        DateTimeOffset end,
        Guid? excludingBookingId,
        CancellationToken cancellationToken)
    {
        var active = ReservationStatuses.Active.ToArray();
        var startUtc = start.ToUniversalTime();
        var endUtc = end.ToUniversalTime();
        return context.Reservations
            .AsNoTracking()
            .AnyAsync(
                reservation => reservation.ProfessionalId == professionalId
                    && reservation.Id != excludingBookingId
                    && reservation.StartsAt < endUtc
                    && reservation.EndsAt > startUtc
                    && active.Contains(reservation.Status),
                cancellationToken);
    }

    public Task<int> ExpireOverduePendingAsync(
        Guid professionalId,
        DateTimeOffset start,
        DateTimeOffset end,
        Guid? excludingBookingId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var startUtc = start.ToUniversalTime();
        var endUtc = end.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        return ExpireAsync(
            context.Reservations.Where(reservation => reservation.ProfessionalId == professionalId
                && reservation.Id != excludingBookingId
                && reservation.StartsAt < endUtc
                && reservation.EndsAt > startUtc
                && reservation.Status == ReservationStatus.Pending
                && reservation.ExpiresAt <= nowUtc),
            cancellationToken);
    }

    public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var nowUtc = now.ToUniversalTime();
        return ExpireAsync(
            context.Reservations.Where(reservation => reservation.Status == ReservationStatus.Pending
                && reservation.ExpiresAt <= nowUtc),
            cancellationToken);
    }

    public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({professionalId.ToString()}, 0))",
            cancellationToken);

    public async Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(
        IReadOnlyCollection<Guid> professionalIds,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var active = ReservationStatuses.Active.ToArray();
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        return await context.Reservations
            .AsNoTracking()
            .Where(reservation => professionalIds.Contains(reservation.ProfessionalId)
                && reservation.StartsAt < toUtc
                && reservation.EndsAt > fromUtc
                && active.Contains(reservation.Status)
                && !(reservation.Status == ReservationStatus.Pending && reservation.ExpiresAt <= nowUtc))
            .OrderBy(reservation => reservation.StartsAt)
            .Select(reservation => new BusyPeriod(reservation.ProfessionalId, reservation.StartsAt, reservation.EndsAt))
            .ToListAsync(cancellationToken);
    }

    private static Task<int> ExpireAsync(IQueryable<Reservation> overdue, CancellationToken cancellationToken) =>
        overdue.ExecuteUpdateAsync(
            updates => updates
                .SetProperty(reservation => reservation.Status, ReservationStatus.Expired)
                .SetProperty(reservation => reservation.Version, reservation => reservation.Version + 1),
            cancellationToken);
}
