using System.Diagnostics;
using System.Diagnostics.Metrics;
using Slotify.Catalog.Contracts;

namespace Slotify.Catalog.Application;

internal sealed class CatalogMetrics
{
    public const string MeterName = "Slotify.Catalog";

    public const string BusinessesRegisteredName = "slotify.catalog.businesses_registered";

    public const string BusinessReadsName = "slotify.catalog.business_reads";

    public const string ServicesAddedName = "slotify.catalog.services_added";

    public const string ProfessionalsAddedName = "slotify.catalog.professionals_added";

    public const string ServiceReadsName = "slotify.catalog.service_reads";

    public const string ServiceListsName = "slotify.catalog.service_lists";

    public const string ProfessionalReadsName = "slotify.catalog.professional_reads";

    public const string ProfessionalListsName = "slotify.catalog.professional_lists";

    public const string ServiceAssignmentsName = "slotify.catalog.service_assignments";

    public const string ServiceUnassignmentsName = "slotify.catalog.service_unassignments";

    public const string ServicesEditedName = "slotify.catalog.services_edited";

    public const string ServicesStatusChangedName = "slotify.catalog.services_status_changed";

    public const string ProfessionalsEditedName = "slotify.catalog.professionals_edited";

    public const string ProfessionalsStatusChangedName = "slotify.catalog.professionals_status_changed";

    public const string WorkingHoursSetName = "slotify.catalog.working_hours_set";

    public const string WorkingHoursReadsName = "slotify.catalog.working_hours_reads";

    public const string DaysOffAddedName = "slotify.catalog.days_off_added";

    public const string DaysOffListsName = "slotify.catalog.days_off_lists";

    public const string DaysOffRemovalsName = "slotify.catalog.days_off_removals";

    public const string ContractCallsName = "slotify.catalog.contract_calls";

    public const string OfferedServicesReadsName = "slotify.catalog.offered_services_reads";

    public const string OperationTag = "operation";

    public const string ActionTag = "action";

    public const string OutcomeTag = "outcome";

    private readonly Counter<long> contractCalls;

    private readonly Counter<long> offeredServicesReads;

    private readonly Counter<long> workingHoursSet;

    private readonly Counter<long> daysOffAdded;

    private readonly Counter<long> daysOffLists;

    private readonly Counter<long> daysOffRemovals;

    private readonly Counter<long> workingHoursReads;

    private readonly Counter<long> servicesEdited;

    private readonly Counter<long> servicesStatusChanged;

    private readonly Counter<long> professionalsEdited;

    private readonly Counter<long> professionalsStatusChanged;

    private readonly Counter<long> businessesRegistered;

    private readonly Counter<long> businessReads;

    private readonly Counter<long> servicesAdded;

    private readonly Counter<long> professionalsAdded;

    private readonly Counter<long> serviceReads;

    private readonly Counter<long> serviceLists;

    private readonly Counter<long> professionalReads;

    private readonly Counter<long> professionalLists;

    private readonly Counter<long> serviceAssignments;

    private readonly Counter<long> serviceUnassignments;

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
        professionalsAdded = meter.CreateCounter<long>(
            ProfessionalsAddedName,
            unit: "{professional}",
            description: "Professional additions by outcome");
        serviceReads = meter.CreateCounter<long>(
            ServiceReadsName,
            unit: "{read}",
            description: "Service reads by id, by outcome");
        serviceLists = meter.CreateCounter<long>(
            ServiceListsName,
            unit: "{list}",
            description: "Service list reads by outcome");
        professionalReads = meter.CreateCounter<long>(
            ProfessionalReadsName,
            unit: "{read}",
            description: "Professional reads by id, by outcome");
        professionalLists = meter.CreateCounter<long>(
            ProfessionalListsName,
            unit: "{list}",
            description: "Professional list reads by outcome");
        serviceAssignments = meter.CreateCounter<long>(
            ServiceAssignmentsName,
            unit: "{assignment}",
            description: "Service assignments to professionals by outcome");
        serviceUnassignments = meter.CreateCounter<long>(
            ServiceUnassignmentsName,
            unit: "{unassignment}",
            description: "Service unassignments from professionals by outcome");
        contractCalls = meter.CreateCounter<long>(
            ContractCallsName,
            unit: "{call}",
            description: "Calls from other modules through the Catalog contracts by operation and outcome");
        offeredServicesReads = meter.CreateCounter<long>(
            OfferedServicesReadsName,
            unit: "{read}",
            description: "Offered services reads by outcome");
        workingHoursSet = meter.CreateCounter<long>(
            WorkingHoursSetName,
            unit: "{week}",
            description: "Weekly working hours replacements by outcome");
        daysOffAdded = meter.CreateCounter<long>(
            DaysOffAddedName,
            unit: "{day_off}",
            description: "Day off additions by outcome");
        daysOffLists = meter.CreateCounter<long>(
            DaysOffListsName,
            unit: "{list}",
            description: "Day off list reads by outcome");
        daysOffRemovals = meter.CreateCounter<long>(
            DaysOffRemovalsName,
            unit: "{day_off}",
            description: "Day off removals by outcome");
        workingHoursReads = meter.CreateCounter<long>(
            WorkingHoursReadsName,
            unit: "{read}",
            description: "Weekly working hours reads by outcome");
        servicesEdited = meter.CreateCounter<long>(
            ServicesEditedName,
            unit: "{service}",
            description: "Service edits by outcome");
        servicesStatusChanged = meter.CreateCounter<long>(
            ServicesStatusChangedName,
            unit: "{service}",
            description: "Service deactivations and reactivations by action and outcome");
        professionalsEdited = meter.CreateCounter<long>(
            ProfessionalsEditedName,
            unit: "{professional}",
            description: "Professional edits by outcome");
        professionalsStatusChanged = meter.CreateCounter<long>(
            ProfessionalsStatusChangedName,
            unit: "{professional}",
            description: "Professional deactivations and reactivations by action and outcome");
    }

    public void OwnershipChecked(bool isOwner) =>
        contractCalls.Add(1, new TagList
        {
            { OperationTag, "is_owner_of" },
            { OutcomeTag, isOwner ? "owner" : "not_owner" },
        });

    public void SchedulingDataRead(SchedulingReadStatus status) =>
        contractCalls.Add(1, new TagList
        {
            { OperationTag, "get_scheduling_data" },
            {
                OutcomeTag, status switch
                {
                    SchedulingReadStatus.Found => "found",
                    SchedulingReadStatus.InvalidRange => "invalid_range",
                    SchedulingReadStatus.BusinessNotFound => "business_not_found",
                    SchedulingReadStatus.ServiceNotFound => "service_not_found",
                    SchedulingReadStatus.ServiceInactive => "service_inactive",
                    SchedulingReadStatus.ProfessionalNotFound => "professional_not_found",
                    SchedulingReadStatus.ProfessionalInactive => "professional_inactive",
                    _ => "professional_does_not_offer_service",
                }
            },
        });

    public void WorkingHoursSet(WorkingHoursSetOutcome outcome) =>
        workingHoursSet.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            WorkingHoursSetOutcome.Success => "success",
            WorkingHoursSetOutcome.Invalid => "invalid",
            _ => "not_found",
        }));

    public void DayOffAdded(DayOffAddOutcome outcome) =>
        daysOffAdded.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            DayOffAddOutcome.Success => "success",
            DayOffAddOutcome.Invalid => "invalid",
            DayOffAddOutcome.Overlap => "overlap",
            _ => "not_found",
        }));

    public void DayOffRemoved(DayOffRemoveOutcome outcome) =>
        daysOffRemovals.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome == DayOffRemoveOutcome.Success ? "success" : "not_found"));

    public void DaysOffListed(DayOffListOutcome outcome) =>
        daysOffLists.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            DayOffListOutcome.Success => "success",
            DayOffListOutcome.Invalid => "invalid",
            _ => "not_found",
        }));

    public void ProfessionalStatusChanged(StatusAction action, StatusOutcome outcome) =>
        professionalsStatusChanged.Add(1, StatusTags(action, outcome));

    public void ProfessionalEdited(ProfessionalEditOutcome outcome) =>
        professionalsEdited.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ProfessionalEditOutcome.Success => "success",
            ProfessionalEditOutcome.Invalid => "invalid",
            _ => "not_found",
        }));

    public void ServiceStatusChanged(StatusAction action, StatusOutcome outcome) =>
        servicesStatusChanged.Add(1, StatusTags(action, outcome));

    public void ServiceEdited(ServiceEditOutcome outcome) =>
        servicesEdited.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ServiceEditOutcome.Success => "success",
            ServiceEditOutcome.Invalid => "invalid",
            ServiceEditOutcome.Duplicate => "duplicate",
            _ => "not_found",
        }));

    public void ServiceAssigned(ServiceAssignmentOutcome outcome) =>
        serviceAssignments.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ServiceAssignmentOutcome.Success => "success",
            ServiceAssignmentOutcome.AlreadyAssigned => "already_assigned",
            ServiceAssignmentOutcome.Inactive => "inactive",
            _ => "not_found",
        }));

    public void ServiceUnassigned(ServiceUnassignmentOutcome outcome) =>
        serviceUnassignments.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ServiceUnassignmentOutcome.Success => "success",
            ServiceUnassignmentOutcome.NotAssigned => "not_assigned",
            _ => "not_found",
        }));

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

    public void ProfessionalAdded(ProfessionalAddOutcome outcome) =>
        professionalsAdded.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            ProfessionalAddOutcome.Success => "success",
            ProfessionalAddOutcome.Invalid => "invalid",
            ProfessionalAddOutcome.LimitReached => "limit_reached",
            _ => "not_found",
        }));

    public void BusinessRead(BusinessReadOutcome outcome) =>
        businessReads.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome switch
        {
            BusinessReadOutcome.Found => "found",
            _ => "not_found",
        }));

    public void OfferedServicesRead(ReadOutcome outcome) =>
        offeredServicesReads.Add(1, new KeyValuePair<string, object?>(OutcomeTag, outcome == ReadOutcome.Found ? "success" : "not_found"));

    public void ServiceRead(ReadOutcome outcome) => serviceReads.Add(1, ReadOutcomeTag(outcome));

    public void ServiceListed(ReadOutcome outcome) => serviceLists.Add(1, ReadOutcomeTag(outcome));

    public void ProfessionalRead(ReadOutcome outcome) => professionalReads.Add(1, ReadOutcomeTag(outcome));

    public void WorkingHoursRead(ReadOutcome outcome) => workingHoursReads.Add(1, ReadOutcomeTag(outcome));

    public void ProfessionalListed(ReadOutcome outcome) => professionalLists.Add(1, ReadOutcomeTag(outcome));

    private static TagList StatusTags(StatusAction action, StatusOutcome outcome) => new()
    {
        { ActionTag, action == StatusAction.Deactivate ? "deactivate" : "reactivate" },
        {
            OutcomeTag, outcome switch
            {
                StatusOutcome.Success => "success",
                StatusOutcome.Unchanged => "unchanged",
                StatusOutcome.LimitReached => "limit_reached",
                _ => "not_found",
            }
        },
    };

    private static KeyValuePair<string, object?> ReadOutcomeTag(ReadOutcome outcome) =>
        new(OutcomeTag, outcome == ReadOutcome.Found ? "found" : "not_found");
}

internal enum StatusAction
{
    Deactivate,
    Reactivate,
}

internal enum StatusOutcome
{
    Success,
    Unchanged,
    LimitReached,
    NotFound,
}

internal enum ReadOutcome
{
    Found,
    NotFound,
}

internal enum ServiceAddOutcome
{
    Success,
    Invalid,
    Duplicate,
    LimitReached,
    NotFound,
}

internal enum ServiceEditOutcome
{
    Success,
    Invalid,
    Duplicate,
    NotFound,
}

internal enum ProfessionalAddOutcome
{
    Success,
    Invalid,
    LimitReached,
    NotFound,
}

internal enum ProfessionalEditOutcome
{
    Success,
    Invalid,
    NotFound,
}

internal enum ServiceAssignmentOutcome
{
    Success,
    AlreadyAssigned,
    Inactive,
    NotFound,
}

internal enum ServiceUnassignmentOutcome
{
    Success,
    NotAssigned,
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

internal enum DayOffAddOutcome
{
    Success,
    Invalid,
    Overlap,
    NotFound,
}

internal enum DayOffRemoveOutcome
{
    Success,
    NotFound,
}

internal enum DayOffListOutcome
{
    Success,
    Invalid,
    NotFound,
}

internal enum WorkingHoursSetOutcome
{
    Success,
    Invalid,
    NotFound,
}
