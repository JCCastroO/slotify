using Microsoft.EntityFrameworkCore;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class ChargeRepository(PaymentsDbContext context) : IChargeRepository
{
    public void Add(Charge charge) => context.Charges.Add(charge);

    public Task<Charge?> GetByBookingIdAsync(Guid bookingId, CancellationToken cancellationToken) =>
        context.Charges.AsNoTracking().FirstOrDefaultAsync(charge => charge.BookingId == bookingId, cancellationToken);

    public Task<Charge?> GetByTxidAsync(string txid, CancellationToken cancellationToken) =>
        context.Charges.AsNoTracking().FirstOrDefaultAsync(charge => charge.Txid == txid, cancellationToken);

    public Task<Charge?> GetByTxidForUpdateAsync(string txid, CancellationToken cancellationToken) =>
        context.Charges
            .FromSqlInterpolated($"SELECT * FROM payments.charges WHERE txid = {txid} FOR NO KEY UPDATE")
            .FirstOrDefaultAsync(cancellationToken);
}
