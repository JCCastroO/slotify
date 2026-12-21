namespace Slotify.Identity.Domain;

public static class IdentityErrors
{
    public static IdentityException EmailInvalid { get; } = new(
        "identity.validation.email_invalid",
        "The email address is not valid.",
        new Dictionary<string, string[]> { ["email"] = ["The email address is not valid."] });

    public static IdentityException EmailTooLong { get; } = new(
        "identity.validation.email_too_long",
        $"The email address must have at most {Email.MaxLength} characters.",
        new Dictionary<string, string[]> { ["email"] = [$"The email address must have at most {Email.MaxLength} characters."] });

    public static IdentityException RoleInvalid { get; } = new(
        "identity.validation.role_invalid",
        "The role is not valid.",
        new Dictionary<string, string[]> { ["role"] = ["The role is not valid."] });

    public static IdentityException UnknownRole { get; } = new(
        "identity.validation.unknown_role",
        "The role is not known. Use owner or professional.",
        new Dictionary<string, string[]> { ["role"] = ["The role is not known. Use owner or professional."] });

    public static IdentityException EmailTaken { get; } =
        new("identity.conflict.email_taken", "The email address is already registered.");

    public static IdentityException RoleAlreadyHeld { get; } =
        new("identity.conflict.role_already_held", "The user already holds this role.");

    public static IdentityException InvalidCredentials { get; } =
        new("identity.unauthorized.invalid_credentials", "The email or password is incorrect.");

    public static IdentityException UserNotFound { get; } =
        new("identity.not_found.user", "The user was not found.");

    public const string SignInBlockedCode = "identity.rate_limited.sign_in_blocked";

    public static IdentityException SignInBlocked(TimeSpan retryAfter) =>
        new(SignInBlockedCode, "Too many failed sign-in attempts. Try again later.", retryAfter: retryAfter);

    public static IdentityException SignInInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("identity.validation.sign_in_invalid", "The sign-in request is not valid.", fieldErrors);

    public static IdentityException RegistrationInvalid(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new("identity.validation.registration_invalid", "The registration request is not valid.", fieldErrors);
}
