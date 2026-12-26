namespace Slotify.Payments.Application;

public interface IPaymentsInbox
{
    Task<bool> TryAddAsync(Guid messageId, string consumer, CancellationToken cancellationToken);
}
