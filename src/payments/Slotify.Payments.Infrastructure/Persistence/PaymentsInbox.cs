using Slotify.Payments.Application;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Inbox;

namespace Slotify.Payments.Infrastructure.Persistence;

internal sealed class PaymentsInbox(InboxWriter<PaymentsDbContext> writer) : IPaymentsInbox
{
    public Task<bool> TryAddAsync(Guid messageId, string consumer, CancellationToken cancellationToken) =>
        writer.TryAddAsync(messageId, consumer, cancellationToken);
}
