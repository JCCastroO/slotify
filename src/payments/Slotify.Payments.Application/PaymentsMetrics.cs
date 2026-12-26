using System.Diagnostics.Metrics;

namespace Slotify.Payments.Application;

internal sealed class PaymentsMetrics
{
    public const string MeterName = "Slotify.Payments";

    public PaymentsMetrics(IMeterFactory meterFactory)
    {
        Meter = meterFactory.Create(MeterName);
    }

    public Meter Meter { get; }
}
