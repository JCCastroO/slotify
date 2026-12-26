using System.Diagnostics.Metrics;

namespace Slotify.Payments.Application;

internal sealed class PaymentsMetrics
{
    public const string MeterName = "Slotify.Payments";

    public const string DepositsRequestedName = "slotify.payments.deposits_requested";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> depositsRequested;

    public PaymentsMetrics(IMeterFactory meterFactory)
    {
        Meter = meterFactory.Create(MeterName);
        depositsRequested = Meter.CreateCounter<long>(
            DepositsRequestedName,
            unit: "{request}",
            description: "Deposit requests by outcome");
    }

    public Meter Meter { get; }

    public void DepositRequested(string outcome) =>
        depositsRequested.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome));
}
