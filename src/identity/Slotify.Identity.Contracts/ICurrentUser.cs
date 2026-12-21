namespace Slotify.Identity.Contracts;

public interface ICurrentUser
{
    Guid? Id { get; }

    IReadOnlyCollection<string> Roles { get; }
}
