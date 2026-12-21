namespace Slotify.Identity.Domain;

public sealed class User
{
    private readonly HashSet<Role> roles = [];

    private User()
    {
        Email = null!;
        PasswordHash = null!;
    }

    private User(Guid id, Email email, string passwordHash)
    {
        Id = id;
        Email = email;
        PasswordHash = passwordHash;
        roles.Add(Role.Client);
    }

    public Guid Id { get; private set; }

    public Email Email { get; private set; }

    public string PasswordHash { get; private set; }

    public IReadOnlyCollection<Role> Roles => roles;

    public static User Register(Email email, string passwordHash)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);

        return new User(Guid.CreateVersion7(), email, passwordHash);
    }

    public void AddRole(Role role)
    {
        ArgumentNullException.ThrowIfNull(role);

        roles.Add(role);
    }
}
