namespace Slotify.Booking.Domain;

public interface IReservationRepository
{
    void Add(Reservation reservation);

    Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Reservation>> ListByClientAsync(
        Guid clientId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Reservation>> ListByBusinessAsync(
        Guid businessId,
        Guid? professionalId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);

    Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken);

    Task<bool> HasActiveOverlapAsync(
        Guid professionalId,
        DateTimeOffset start,
        DateTimeOffset end,
        Guid? excludingBookingId,
        CancellationToken cancellationToken);

    Task<int> ExpireOverduePendingAsync(
        Guid professionalId,
        DateTimeOffset start,
        DateTimeOffset end,
        Guid? excludingBookingId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken);

    Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(
        IReadOnlyCollection<Guid> professionalIds,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
