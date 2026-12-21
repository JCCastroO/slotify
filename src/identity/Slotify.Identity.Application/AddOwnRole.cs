using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

public sealed record UserRoles(Guid Id, IReadOnlyCollection<string> Roles);

public sealed record AddOwnRole(Guid UserId, string? Role) : IRequest<Result<UserRoles>>;

internal sealed class AddOwnRoleHandler(
    IUserRepository users,
    IIdentityUnitOfWork unitOfWork,
    IdentityMetrics metrics,
    ILogger<AddOwnRoleHandler> logger) : IRequestHandler<AddOwnRole, Result<UserRoles>>
{
    public async Task<Result<UserRoles>> Handle(AddOwnRole request, CancellationToken cancellationToken)
    {
        if (!Role.Parse(request.Role).TryGetValue(out var role))
        {
            return Result.Error<UserRoles>(IdentityErrors.UnknownRole);
        }

        var user = await users.GetByIdAsync(request.UserId, cancellationToken);
        if (user is null)
        {
            return Result.Error<UserRoles>(IdentityErrors.UserNotFound);
        }

        var granted = !user.Roles.Contains(role);
        if (granted)
        {
            user.AddRole(role);
            var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
            if (!saved.IsSuccess)
            {
                if (!ReferenceEquals(saved.Exception, IdentityErrors.RoleAlreadyHeld))
                {
                    return Result.Error<UserRoles>(saved.Exception!);
                }

                granted = false;
                user = await users.GetByIdAsync(request.UserId, cancellationToken);
                if (user is null)
                {
                    return Result.Error<UserRoles>(IdentityErrors.UserNotFound);
                }
            }
        }

        metrics.RoleGrant(role, granted);
        logger.LogInformation("Role {Role} {Outcome} for user {UserId}", role.Value, granted ? "granted" : "already held", user.Id);
        return Result.Success(new UserRoles(user.Id, user.Roles.Select(held => held.Value).ToList()));
    }
}
