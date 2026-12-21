namespace Slotify.Identity.Application;

public interface IPasswordHasher
{
    string Hash(string password);
}
