using OperationResult;

namespace Slotify.Identity.Domain;

public sealed record Role
{
    public static Role Client { get; } = new("client");

    public static Role Professional { get; } = new("professional");

    public static Role Owner { get; } = new("owner");

    public static IReadOnlyList<Role> All { get; } = [Client, Professional, Owner];

    private Role(string value) => Value = value;

    public string Value { get; }

    public static Result<Role> Parse(string? input)
    {
        var role = All.FirstOrDefault(candidate => candidate.Value == input);
        return role is null
            ? Result.Error<Role>(IdentityErrors.RoleInvalid)
            : Result.Success(role);
    }

    public override string ToString() => Value;
}
