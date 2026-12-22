namespace Slotify.Catalog.Domain;

public sealed class ProfessionalService
{
    private ProfessionalService()
    {
    }

    internal ProfessionalService(Guid businessId, Guid professionalId, Guid serviceId)
    {
        BusinessId = businessId;
        ProfessionalId = professionalId;
        ServiceId = serviceId;
    }

    public Guid BusinessId { get; private set; }

    public Guid ProfessionalId { get; private set; }

    public Guid ServiceId { get; private set; }
}
