using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using OperationResult;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Infrastructure.Persistence;

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options), IIdentityUnitOfWork, IIdentityTransactions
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
            ChangeTracker.Clear();
            return Result.Error(error);
        }
    }

    Task<Result<T>> IIdentityTransactions.ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded,
        CancellationToken cancellationToken) =>
        Database.CreateExecutionStrategy().ExecuteAsync(
            new ExecutionState<T>(work, verifySucceeded),
            RunAttemptAsync,
            VerifyCommitAsync,
            cancellationToken);

    private async Task<Result<T>> RunAttemptAsync<T>(ExecutionState<T> state, CancellationToken cancellationToken)
    {
        ChangeTracker.Clear();
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);

        var result = await state.Work(cancellationToken);
        if (!result.IsSuccess)
        {
            await transaction.RollbackAsync(cancellationToken);
            ChangeTracker.Clear();
            return result;
        }

        state.Result = result;
        state.CommitFailed = true;
        await transaction.CommitAsync(cancellationToken);
        state.CommitFailed = false;
        return result;
    }

    private async Task<ExecutionResult<Result<T>>> VerifyCommitAsync<T>(ExecutionState<T> state, CancellationToken cancellationToken)
    {
        if (!state.CommitFailed || state.VerifySucceeded is null || !state.Result.TryGetValue(out var value))
        {
            return new ExecutionResult<Result<T>>(false, default);
        }

        ChangeTracker.Clear();
        var succeeded = await state.VerifySucceeded(value, cancellationToken);
        return new ExecutionResult<Result<T>>(succeeded, succeeded ? state.Result : default);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<UserRole>(userRole =>
        {
            userRole.ToTable("user_roles", table => table.HasCheckConstraint(
                "ck_user_roles_role",
                "role IN ('client', 'professional', 'owner')"));
            userRole.Property(entity => entity.UserId).HasColumnName("user_id");
            userRole.Property(entity => entity.Role)
                .HasColumnName("role")
                .HasConversion(
                    role => role.Value,
                    value => ReadRole(value));
            userRole.HasKey(entity => new { entity.UserId, entity.Role }).HasName(UserRolesPrimaryKey);
        });

        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("users");
            user.HasKey(entity => entity.Id);
            user.Property(entity => entity.Id).HasColumnName("id").ValueGeneratedNever();
            user.Property(entity => entity.PasswordHash).HasColumnName("password_hash").IsRequired();

            user.Property(entity => entity.Email)
                .HasColumnName("email")
                .HasMaxLength(Email.MaxLength)
                .IsRequired()
                .HasConversion(
                    email => email.Value,
                    value => ReadEmail(value));
            user.HasIndex(entity => entity.Email).IsUnique().HasDatabaseName(UniqueEmailIndex);
            user.Ignore(entity => entity.Roles);
            user.HasMany<UserRole>("userRoles").WithOne().HasForeignKey(userRole => userRole.UserId);
            user.Navigation("userRoles").AutoInclude();
        });
    }

    private static Email ReadEmail(string value) =>
        Email.Create(value).TryGetValue(out var email) ? email : throw new InvalidOperationException("Stored email is invalid.");

    private static Role ReadRole(string value) =>
        Role.Parse(value).TryGetValue(out var role) ? role : throw new InvalidOperationException("Stored role is invalid.");

    private static IdentityException? Translate(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: UniqueViolation } postgres
            ? postgres.ConstraintName switch
            {
                UniqueEmailIndex => IdentityErrors.EmailTaken,
                UserRolesPrimaryKey => IdentityErrors.RoleAlreadyHeld,
                _ => null,
            }
            : null;

    private sealed class ExecutionState<T>(
        Func<CancellationToken, Task<Result<T>>> work,
        Func<T, CancellationToken, Task<bool>>? verifySucceeded)
    {
        public Func<CancellationToken, Task<Result<T>>> Work => work;

        public Func<T, CancellationToken, Task<bool>>? VerifySucceeded => verifySucceeded;

        public Result<T> Result { get; set; }

        public bool CommitFailed { get; set; }
    }
}
