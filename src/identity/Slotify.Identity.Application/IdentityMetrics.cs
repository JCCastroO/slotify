using System.Diagnostics.Metrics;

namespace Slotify.Identity.Application;

internal sealed class IdentityMetrics
{
    public const string MeterName = "Slotify.Identity";

    public const string RegistrationsName = "slotify.identity.registrations";

    public const string SignInsName = "slotify.identity.sign_ins";

    public const string SignInDurationName = "slotify.identity.sign_in.duration";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> registrations;

    private readonly Counter<long> signIns;

    private readonly Histogram<double> signInDuration;

    public IdentityMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        registrations = meter.CreateCounter<long>(RegistrationsName, unit: "{registration}", description: "Registration attempts by outcome");
        signIns = meter.CreateCounter<long>(SignInsName, unit: "{sign_in}", description: "Sign-in attempts by outcome");
        signInDuration = meter.CreateHistogram<double>(SignInDurationName, unit: "s", description: "Sign-in handling duration");
    }

    public void Registration(RegistrationOutcome outcome) =>
        registrations.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            RegistrationOutcome.Success => "success",
            RegistrationOutcome.Duplicate => "duplicate",
            _ => "invalid",
        }));

    public void SignIn(SignInOutcome outcome, TimeSpan duration)
    {
        var tag = new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            SignInOutcome.Success => "success",
            SignInOutcome.InvalidCredentials => "invalid_credentials",
            _ => "invalid",
        });
        signIns.Add(1, tag);
        signInDuration.Record(duration.TotalSeconds, tag);
    }
}

internal enum RegistrationOutcome
{
    Success,
    Duplicate,
    Invalid,
}

internal enum SignInOutcome
{
    Success,
    InvalidCredentials,
    Invalid,
}
