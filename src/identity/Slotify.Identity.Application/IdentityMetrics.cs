using System.Diagnostics.Metrics;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

internal sealed class IdentityMetrics
{
    public const string MeterName = "Slotify.Identity";

    public const string RegistrationsName = "slotify.identity.registrations";

    public const string SignInsName = "slotify.identity.sign_ins";

    public const string SignInDurationName = "slotify.identity.sign_in.duration";

    public const string RoleGrantsName = "slotify.identity.role_grants";

    public const string RoleTag = "role";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> registrations;

    private readonly Counter<long> signIns;

    private readonly Counter<long> roleGrants;

    private readonly Histogram<double> signInDuration;

    public IdentityMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        registrations = meter.CreateCounter<long>(RegistrationsName, unit: "{registration}", description: "Registration attempts by outcome");
        signIns = meter.CreateCounter<long>(SignInsName, unit: "{sign_in}", description: "Sign-in attempts by outcome");
        roleGrants = meter.CreateCounter<long>(RoleGrantsName, unit: "{grant}", description: "Self-service role grants by role and outcome");
        signInDuration = meter.CreateHistogram<double>(SignInDurationName, unit: "s", description: "Sign-in handling duration");
    }

    public void Registration(RegistrationOutcome outcome) =>
        registrations.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            RegistrationOutcome.Success => "success",
            RegistrationOutcome.Duplicate => "duplicate",
            _ => "invalid",
        }));

    public void RoleGrant(Role role, bool granted) =>
        roleGrants.Add(
            1,
            new KeyValuePair<string, object?>(RoleTag, role.Value),
            new KeyValuePair<string, object?>(OutcomeTag, granted ? "granted" : "already_held"));

    public void SignIn(SignInOutcome outcome, TimeSpan duration)
    {
        var tag = new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            SignInOutcome.Success => "success",
            SignInOutcome.InvalidCredentials => "invalid_credentials",
            SignInOutcome.Blocked => "blocked",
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
    Blocked,
    Invalid,
}
