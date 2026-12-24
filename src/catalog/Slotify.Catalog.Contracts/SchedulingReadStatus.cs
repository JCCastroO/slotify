namespace Slotify.Catalog.Contracts;

public enum SchedulingReadStatus
{
    Found,
    InvalidRange,
    BusinessNotFound,
    ServiceNotFound,
    ServiceInactive,
    ProfessionalNotFound,
    ProfessionalInactive,
    ProfessionalDoesNotOfferService,
}
