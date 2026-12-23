using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

public sealed record RegisteredUser(Guid Id, IReadOnlyList<string> Roles);

public sealed record RegisterUser(string? Email, string? Password) : IRequest<Result<RegisteredUser>>
{
    public const int PasswordMinLength = 12;

    public const int PasswordMaxLength = 128;

    public override string ToString() => nameof(RegisterUser);
}

internal sealed class RegisterUserHandler(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IIdentityUnitOfWork unitOfWork,
    IIdentityTransactions transactions,
    IdentityMetrics metrics,
    ILogger<RegisterUserHandler> logger) : IRequestHandler<RegisterUser, Result<RegisteredUser>>
{
    public async Task<Result<RegisteredUser>> Handle(RegisterUser request, CancellationToken cancellationToken)
    {
        var fieldErrors = new Dictionary<string, string[]>();
        var email = Domain.Email.Create(request.Email);
        if (!email.TryGetValue(out var validEmail))
        {
            fieldErrors["email"] = EmailErrors(email.Exception);
        }

        var password = request.Password;
        if (password is null || password.Length is < RegisterUser.PasswordMinLength or > RegisterUser.PasswordMaxLength)
        {
            fieldErrors["password"] =
                [$"The password must have between {RegisterUser.PasswordMinLength} and {RegisterUser.PasswordMaxLength} characters."];
        }

        if (fieldErrors.Count > 0)
        {
            metrics.Registration(RegistrationOutcome.Invalid);
            logger.LogInformation("Registration rejected: invalid fields {Fields}", string.Join(',', fieldErrors.Keys));
            return Result.Error<RegisteredUser>(IdentityErrors.RegistrationInvalid(fieldErrors));
        }

        var hash = passwordHasher.Hash(password!);
        var registered = await transactions.ExecuteAsync(
            async ct =>
            {
                var user = User.Register(validEmail!, hash);
                users.Add(user);

                var saved = await unitOfWork.SaveChangesAsync(ct);
                return saved.IsSuccess
                    ? Result.Success(new RegisteredUser(user.Id, user.Roles.Select(role => role.Value).ToList()))
                    : Result.Error<RegisteredUser>(saved.Exception!);
            },
            async (created, ct) => await users.GetByIdAsync(created.Id, ct) is not null,
            cancellationToken);

        if (!registered.TryGetValue(out var value))
        {
            if (ReferenceEquals(registered.Exception, IdentityErrors.EmailTaken))
            {
                metrics.Registration(RegistrationOutcome.Duplicate);
                logger.LogInformation("Registration rejected: email already registered");
            }

            return registered;
        }

        metrics.Registration(RegistrationOutcome.Success);
        logger.LogInformation("User {UserId} registered", value.Id);
        return registered;
    }

    private static string[] EmailErrors(Exception? error) =>
        error?.Data[IdentityException.FieldErrorsDataKey] is Dictionary<string, string[]> fields && fields.TryGetValue("email", out var messages)
            ? messages
            : ["The email address is not valid."];
}
