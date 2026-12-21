using Microsoft.EntityFrameworkCore;
using Npgsql;
using OperationResult;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Infrastructure.Persistence;

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options), IIdentityUnitOfWork
{
    public const string Schema = "identity";

    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    public const string UniqueEmailIndex = "ux_users_email";

    public const string UserRolesPrimaryKey = "pk_user_roles";

    private const string UniqueViolation = PostgresErrorCodes.UniqueViolation;

    public DbSet<User> Users => Set<User>();

    async Task<Result> IIdentityUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateException exception) when (Translate(exception) is { } error)
        {
            return Result.Error(error);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("users");
            user.HasKey(entity => entity.Id);
            user.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
            user.Property(entity => entity.PasswordHash).HasColumnName("password_hash").IsRequired();

            user.OwnsOne(entity => entity.Email, email =>
            {
                email.Property(value => value.Value).HasColumnName("email").HasMaxLength(Email.MaxLength).IsRequired();
                email.HasIndex(value => value.Value).IsUnique().HasDatabaseName(UniqueEmailIndex);
            });
            user.Navigation(entity => entity.Email).IsRequired();

            user.OwnsMany(entity => entity.Roles, role =>
            {
                role.ToTable("user_roles", table => table.HasCheckConstraint(
                    "ck_user_roles_role",
                    "role IN ('client', 'professional', 'owner')"));
                role.WithOwner().HasForeignKey("user_id");
                role.Property(value => value.Value).HasColumnName("role").IsRequired();
                role.HasKey("user_id", nameof(Role.Value)).HasName(UserRolesPrimaryKey);
            });
            user.Navigation(entity => entity.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }

    private static IdentityException? Translate(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation } postgres
            ? postgres.ConstraintName switch
            {
                UniqueEmailIndex => IdentityErrors.EmailTaken,
                UserRolesPrimaryKey => IdentityErrors.RoleAlreadyHeld,
                _ => null,
            }
            : null;
}
