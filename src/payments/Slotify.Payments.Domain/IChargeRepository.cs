namespace Slotify.Payments.Domain;

public interface IChargeRepository
{
    void Add(Charge charge);

    Task<Charge?> GetByBookingIdAsync(Guid bookingId, CancellationToken cancellationToken);

    Task<Charge?> GetByTxidAsync(string txid, CancellationToken cancellationToken);

    Task<Charge?> GetByTxidForUpdateAsync(string txid, CancellationToken cancellationToken);
}
