namespace Slotify.Identity.Domain;

public sealed class User
{
    private readonly List<UserRole> userRoles = [];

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
        userRoles.Add(new UserRole(id, Role.Client));
    }

    public Guid Id { get; private set; }

    public Email Email { get; private set; }

    public string PasswordHash { get; private set; }

    public IReadOnlyCollection<Role> Roles => userRoles.Select(userRole => userRole.Role).ToList();

    public static User Register(Email email, string passwordHash)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);

        return new User(Guid.CreateVersion7(), email, passwordHash);
    }

    public void AddRole(Role role)
    {
        ArgumentNullException.ThrowIfNull(role);

        if (userRoles.All(userRole => userRole.Role != role))
        {
            userRoles.Add(new UserRole(Id, role));
        }
    }
}
