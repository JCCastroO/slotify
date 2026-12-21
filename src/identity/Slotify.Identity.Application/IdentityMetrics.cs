using System.Diagnostics.Metrics;

namespace Slotify.Identity.Application;

internal sealed class IdentityMetrics
{
    public const string MeterName = "Slotify.Identity";

    public const string RegistrationsName = "slotify.identity.registrations";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> registrations;

    public IdentityMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        registrations = meter.CreateCounter<long>(RegistrationsName, unit: "{registration}", description: "Registration attempts by outcome");
    }

    public void Registration(RegistrationOutcome outcome) =>
        registrations.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            RegistrationOutcome.Success => "success",
            RegistrationOutcome.Duplicate => "duplicate",
            _ => "invalid",
        }));
}

internal enum RegistrationOutcome
{
    Success,
    Duplicate,
    Invalid,
}
