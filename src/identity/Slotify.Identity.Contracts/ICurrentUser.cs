namespace Slotify.Identity.Contracts;

public interface ICurrentUser
{
    Guid? UserId { get; }

    IReadOnlyCollection<string> Roles { get; }
}
