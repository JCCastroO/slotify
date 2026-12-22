using System.Diagnostics.Metrics;

namespace Slotify.Catalog.Application;

internal sealed class CatalogMetrics
{
    public const string MeterName = "Slotify.Catalog";

    public const string BusinessesRegisteredName = "slotify.catalog.businesses_registered";

    public const string BusinessReadsName = "slotify.catalog.business_reads";

    public const string ServicesAddedName = "slotify.catalog.services_added";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> businessesRegistered;

    private readonly Counter<long> businessReads;

    private readonly Counter<long> servicesAdded;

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
        servicesAdded = meter.CreateCounter<long>(
            ServicesAddedName,
            unit: "{service}",
            description: "Service additions by outcome");
    }

    public void BusinessRegistered(BusinessRegistrationOutcome outcome) =>
        businessesRegistered.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            BusinessRegistrationOutcome.Success => "success",
            BusinessRegistrationOutcome.Duplicate => "duplicate",
            _ => "invalid",
        }));

    public void ServiceAdded(ServiceAddOutcome outcome) =>
        servicesAdded.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ServiceAddOutcome.Success => "success",
            ServiceAddOutcome.Invalid => "invalid",
            ServiceAddOutcome.Duplicate => "duplicate",
            ServiceAddOutcome.LimitReached => "limit_reached",
            _ => "not_found",
        }));

    public void BusinessRead(BusinessReadOutcome outcome) =>
        businessReads.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            BusinessReadOutcome.Found => "found",
            _ => "not_found",
        }));
}

internal enum ServiceAddOutcome
{
    Success,
    Invalid,
    Duplicate,
    LimitReached,
    NotFound,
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
