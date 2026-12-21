using System.Diagnostics.Metrics;

namespace Slotify.Catalog.Application;

internal sealed class CatalogMetrics
{
    public const string MeterName = "Slotify.Catalog";

    public const string BusinessesRegisteredName = "slotify.catalog.businesses_registered";

    public const string BusinessReadsName = "slotify.catalog.business_reads";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> businessesRegistered;

    private readonly Counter<long> businessReads;

    public CatalogMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        businessesRegistered = meter.CreateCounter<long>(
            BusinessesRegisteredName,
            unit: "{business}",
            description: "Business registration attempts by outcome");
        businessReads = meter.CreateCounter<long>(
            BusinessReadsName,
            unit: "{read}",
            description: "Business reads by id, by outcome");
    }

    public void BusinessRegistered(BusinessRegistrationOutcome outcome) =>
        businessesRegistered.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            BusinessRegistrationOutcome.Success => "success",
            BusinessRegistrationOutcome.Duplicate => "duplicate",
            _ => "invalid",
        }));

    public void BusinessRead(BusinessReadOutcome outcome) =>
        businessReads.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            BusinessReadOutcome.Found => "found",
            _ => "not_found",
        }));
}

internal enum BusinessReadOutcome
{
    Found,
    NotFound,
}

internal enum BusinessRegistrationOutcome
{
    Success,
    Invalid,
    Duplicate,
}
