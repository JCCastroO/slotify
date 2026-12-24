namespace Slotify.Catalog.Domain;

public static class CatalogErrors
{
    public static CatalogException BusinessNameInvalid { get; } = new(
        "catalog.validation.business_invalid",
        "The business name is not valid.",
        new Dictionary<string, string[]> { ["name"] = [NameMessage] });

    public static CatalogException BusinessTimeZoneInvalid { get; } = new(
        "catalog.validation.business_invalid",
        "The business time zone is not valid.",
        new Dictionary<string, string[]> { ["timeZone"] = [TimeZoneMessage] });

    public static CatalogException BusinessNameTaken { get; } =
        new("catalog.conflict.business_name_taken", "The owner already has a business with this name.");

    public static CatalogException BusinessNotFound { get; } =
        new("catalog.not_found.business", "The business was not found.");

    public static CatalogException ServiceNameTaken { get; } =
        new("catalog.conflict.service_name_taken", "The business already has a service with this name.");

    public static CatalogException ServiceLimitReached { get; } = new(
        "catalog.conflict.service_limit_reached",
        $"The business reached the limit of {Service.MaxPerBusiness} services.");

    public static CatalogException ServiceNotFound { get; } =
        new("catalog.not_found.service", "The service was not found.");

    public static CatalogException ServiceAlreadyAssigned { get; } = new(
        "catalog.conflict.service_already_assigned",
        "The service is already assigned to the professional.");

    public static CatalogException ServiceAlreadyUnassigned { get; } = new(
        "catalog.conflict.service_already_unassigned",
        "The service was already unassigned from the professional.");

    public static CatalogException ServiceInactive { get; } = new(
        "catalog.conflict.service_inactive",
        "The service is inactive. Reactivate it before assigning it to a professional.");

    public static CatalogException ProfessionalInactive { get; } = new(
        "catalog.conflict.professional_inactive",
        "The professional is inactive. Reactivate the professional before assigning a service.");

    public static CatalogException ProfessionalLimitReached { get; } = new(
        "catalog.conflict.professional_limit_reached",
        $"The business reached the limit of {Professional.MaxPerBusiness} professionals.");

    public static CatalogException ProfessionalNotFound { get; } =
        new("catalog.not_found.professional", "The professional was not found.");

    public static CatalogException DayOffNotFound { get; } =
        new("catalog.not_found.day_off", "The day off was not found.");

    public static string NameMessage =>
        $"The name must have between 1 and {BusinessName.MaxLength} characters and no control characters.";

    public static string TimeZoneMessage => "The time zone must be a valid IANA id, such as America/Sao_Paulo.";

    public static string DurationMessage =>
        $"The duration must be between {ServiceDuration.MinMinutes} and {ServiceDuration.MaxMinutes} minutes, in multiples of {ServiceDuration.StepMinutes}.";

    public static string PriceMessage =>
        $"The price must be between 0 and {ServicePrice.MaxInCents} cents.";

    public static CatalogException ServiceNameTakenByInactive(Guid existingServiceId)
    {
        var error = new CatalogException(
            "catalog.conflict.service_name_taken",
            "The business already has an inactive service with this name. Reactivate it or rename it.");
        error.Data[CatalogException.ExistingServiceIdDataKey] = existingServiceId;
        return error;
    }

    public static string IntervalMessage =>
        $"The interval must start before it ends, use HH:mm in multiples of {WorkingInterval.StepMinutes} minutes and end at {WorkingInterval.LatestEnd:HH:mm} at the latest.";

    public static CatalogException InvalidInterval(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.invalid_interval", "The working hours are not valid.", fieldErrors);

    public static CatalogException IntervalsOverlap(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.intervals_overlap", "The working hours have overlapping intervals.", fieldErrors);

    public static CatalogException DayOffOverlap { get; } = new(
        "catalog.conflict.day_off_overlap",
        "The professional already has a day off that overlaps this range.");

    public static string DayOffRangeMessage =>
        $"The end date must not be before the start date, and the range can have at most {DayOff.MaxDays} days.";

    public static string DayOffDateMessage => "The date must be a valid date in the yyyy-MM-dd format.";

    public static CatalogException DayOffInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.day_off_invalid", "The day off is not valid.", fieldErrors);

    public static string DayOffFilterRangeMessage =>
        $"The to date must not be before the from date, and the range can have at most {DayOff.MaxDays} days.";

    public static CatalogException DayOffRangeInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.day_off_range_invalid", "The days off range is not valid.", fieldErrors);

    public static CatalogException BusinessInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.business_invalid", "The business is not valid.", fieldErrors);

    public static CatalogException ServiceInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.service_invalid", "The service is not valid.", fieldErrors);

    public static CatalogException ProfessionalInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("catalog.validation.professional_invalid", "The professional is not valid.", fieldErrors);
}
