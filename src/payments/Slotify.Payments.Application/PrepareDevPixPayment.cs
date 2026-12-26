using System.Text.Json;
using MediatR;
using OperationResult;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Application;

public sealed record PrepareDevPixPayment(string Txid) : IRequest<Result<DevPixWebhook>>;

public sealed record DevPixWebhook(Guid EventId, byte[] Body, string Timestamp, string Signature)
{
    public override string ToString() => nameof(DevPixWebhook);
}

internal sealed class PrepareDevPixPaymentHandler(
    IChargeRepository charges,
    PixWebhookSigner signer,
    TimeProvider timeProvider) : IRequestHandler<PrepareDevPixPayment, Result<DevPixWebhook>>
{
    public async Task<Result<DevPixWebhook>> Handle(PrepareDevPixPayment request, CancellationToken cancellationToken)
    {
        var charge = ProcessPixWebhookHandler.TxidPattern().IsMatch(request.Txid)
            ? await charges.GetByTxidAsync(request.Txid, cancellationToken)
            : null;
        if (charge is null)
        {
            return Result.Error<DevPixWebhook>(PaymentsErrors.ChargeNotFound);
        }

        var eventId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            eventId,
            txid = charge.Txid,
            amountInCents = charge.AmountInCents,
            paidAt = timeProvider.GetUtcNow(),
        });
        var signed = signer.Sign(body);
        return Result.Success(new DevPixWebhook(eventId, body, signed.Timestamp, signed.Signature));
    }
}
