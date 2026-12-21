using MediatR;
using OperationResult;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Application;

public sealed record CurrentUserProfile(Guid Id, string Email, IReadOnlyCollection<string> Roles)
{
    public override string ToString() => nameof(CurrentUserProfile);
}

public sealed record GetCurrentUser(Guid UserId) : IRequest<Result<CurrentUserProfile>>;

internal sealed class GetCurrentUserHandler(IUserRepository users) : IRequestHandler<GetCurrentUser, Result<CurrentUserProfile>>
{
    public async Task<Result<CurrentUserProfile>> Handle(GetCurrentUser request, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(request.UserId, cancellationToken);
        return user is null
            ? Result.Error<CurrentUserProfile>(IdentityErrors.UserNotFound)
            : Result.Success(new CurrentUserProfile(user.Id, user.Email.Value, user.Roles.Select(role => role.Value).ToList()));
    }
}
