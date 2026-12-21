using Microsoft.EntityFrameworkCore;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Infrastructure.Persistence;

internal sealed class UserRepository(IdentityDbContext context) : IUserRepository
{
    public void Add(User user) => context.Users.Add(user);

    public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Users.FirstOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken) =>
        context.Users.FirstOrDefaultAsync(user => user.Email.Value == email.Value, cancellationToken);
}
