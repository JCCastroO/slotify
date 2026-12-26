using System.Diagnostics.Metrics;

namespace Slotify.Payments.Application;

internal sealed class PaymentsMetrics
{
    public const string MeterName = "Slotify.Payments";

    public const string DepositsRequestedName = "slotify.payments.deposits_requested";

    public const string WebhooksReceivedName = "slotify.payments.webhooks_received";

    public const string RefundsSimulatedName = "slotify.payments.refunds_simulated";

    public const string WebhooksRejectedName = "slotify.payments.webhooks_rejected";

    public const string OutcomeTag = "outcome";

    public const string ReasonTag = "reason";

    private readonly Counter<long> depositsRequested;
    private readonly Counter<long> webhooksReceived;
    private readonly Counter<long> refundsSimulated;
    private readonly Counter<long> webhooksRejected;

    public PaymentsMetrics(IMeterFactory meterFactory)
    {
        Meter = meterFactory.Create(MeterName);
        depositsRequested = Meter.CreateCounter<long>(
            DepositsRequestedName,
            unit: "{request}",
            description: "Deposit requests by outcome");
        webhooksReceived = Meter.CreateCounter<long>(
            WebhooksReceivedName,
            unit: "{request}",
            description: "Signed webhook requests by outcome");
        refundsSimulated = Meter.CreateCounter<long>(
            RefundsSimulatedName,
            unit: "{refund}",
            description: "Simulated refunds by reason");
        webhooksRejected = Meter.CreateCounter<long>(
            WebhooksRejectedName,
            unit: "{request}",
            description: "Webhook requests rejected by the signature check, by reason");
    }

    public Meter Meter { get; }

    public void DepositRequested(string outcome) =>
        depositsRequested.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void WebhookReceived(string outcome) =>
        webhooksReceived.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));

    public void RefundSimulated(string reason) =>
        refundsSimulated.Add(1, new KeyValuePair<string, object?>(ReasonTag, reason));

    public void WebhookRejected(string reason) =>
        webhooksRejected.Add(1, new KeyValuePair<string, object?>(ReasonTag, reason));
}
