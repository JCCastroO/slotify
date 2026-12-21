using System.Diagnostics;
using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

public sealed record SignedIn(AccessToken Token)
{
    public override string ToString() => nameof(SignedIn);
}

public sealed record SignIn(string? Email, string? Password, string ClientKey) : IRequest<Result<SignedIn>>
{
    public override string ToString() => nameof(SignIn);
}

internal sealed class SignInHandler(
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IAccessTokenIssuer tokenIssuer,
    ISignInAttemptLimiter attempts,
    IdentityMetrics metrics,
    ILogger<SignInHandler> logger) : IRequestHandler<SignIn, Result<SignedIn>>
{
    public async Task<Result<SignedIn>> Handle(SignIn request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await Authenticate(request, cancellationToken);
        metrics.SignIn(OutcomeOf(result), Stopwatch.GetElapsedTime(started));
        return result;
    }

    private async Task<Result<SignedIn>> Authenticate(SignIn request, CancellationToken cancellationToken)
    {
        var fieldErrors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            fieldErrors["email"] = ["The email is required."];
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            fieldErrors["password"] = ["The password is required."];
        }
        else if (request.Password.Length > RegisterUser.PasswordMaxLength)
        {
            fieldErrors["password"] = [$"The password must have at most {RegisterUser.PasswordMaxLength} characters."];
        }

        if (fieldErrors.Count > 0)
        {
            logger.LogInformation("Sign-in rejected: invalid fields {Fields}", string.Join(',', fieldErrors.Keys));
            return Result.Error<SignedIn>(IdentityErrors.SignInInvalid(fieldErrors));
        }

        var email = Domain.Email.Create(request.Email);
        var emailKey = email.TryGetValue(out var validEmail) ? validEmail.Value : request.Email!.Trim().ToLowerInvariant();

        var attempt = await attempts.StartAsync(emailKey, request.ClientKey, cancellationToken);
        if (!attempt.Allowed)
        {
            logger.LogInformation("Sign-in blocked after repeated failed attempts");
            return Result.Error<SignedIn>(IdentityErrors.SignInBlocked(attempt.RetryAfter));
        }

        var user = validEmail is not null
            ? await users.GetByEmailAsync(validEmail, cancellationToken)
            : null;

        var verified = passwordHasher.Verify(user?.PasswordHash ?? passwordHasher.DummyHash, request.Password!);
        if (user is null || !verified)
        {
            logger.LogInformation("Sign-in rejected: invalid credentials");
            return Result.Error<SignedIn>(IdentityErrors.InvalidCredentials);
        }

        await attempts.ClearAsync(emailKey, request.ClientKey, cancellationToken);
        var token = tokenIssuer.Issue(user.Id, user.Roles);
        logger.LogInformation("User {UserId} signed in", user.Id);
        return Result.Success(new SignedIn(token));
    }

    private static SignInOutcome OutcomeOf(Result<SignedIn> result) =>
        result.IsSuccess ? SignInOutcome.Success
        : ReferenceEquals(result.Exception, IdentityErrors.InvalidCredentials) ? SignInOutcome.InvalidCredentials
        : result.Exception is IdentityException { Code: IdentityErrors.SignInBlockedCode } ? SignInOutcome.Blocked
        : SignInOutcome.Invalid;
}
