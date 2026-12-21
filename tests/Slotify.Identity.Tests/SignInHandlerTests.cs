using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class SignInHandlerTests
{
    private const string Password = "Tr0ub4dor&3-horse";

    private const string StoredEmail = "ana.silva@example.com";

    private static readonly DateTimeOffset Expiry = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly CountingHasher hasher = new();
    private readonly FakeUsers users = new();
    private readonly FakeIssuer issuer = new();
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    public SignInHandlerTests() =>
        users.Stored = User.Register(Email.Create(StoredEmail).TryGetValue(out var email) ? email : throw new InvalidOperationException(), "hashed:" + Password);

    private SignInHandler CreateHandler() => new(
        users,
        hasher,
        issuer,
        new IdentityMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<SignInHandler>());

    [Fact]
    public async Task Correct_credentials_issue_a_token_for_the_user_and_its_roles()
    {
        var result = await CreateHandler().Handle(new SignIn("  Ana.Silva@Example.com ", Password), default);

        Assert.True(result.TryGetValue(out var signedIn));
        Assert.Equal("token-value", signedIn.Token.Value);
        Assert.Equal(Expiry, signedIn.Token.ExpiresAt);
        Assert.Equal(users.Stored!.Id, issuer.UserId);
        Assert.Equal([Role.Client], issuer.Roles);
        Assert.Equal(1, hasher.VerifyCalls.Count);
    }

    [Fact]
    public async Task Wrong_password_runs_one_verification_against_the_stored_hash()
    {
        var result = await CreateHandler().Handle(new SignIn(StoredEmail, Password + "x"), default);

        Assert.Same(IdentityErrors.InvalidCredentials, result.Exception);
        Assert.Equal(["hashed:" + Password], hasher.VerifyCalls);
        Assert.Null(issuer.UserId);
    }

    [Theory]
    [InlineData("nobody@example.com")]
    [InlineData("not-an-email")]
    [InlineData("a@b")]
    public async Task Unknown_or_malformed_email_runs_one_verification_against_the_dummy_hash(string email)
    {
        var result = await CreateHandler().Handle(new SignIn(email, Password), default);

        Assert.Same(IdentityErrors.InvalidCredentials, result.Exception);
        Assert.Equal([hasher.DummyHash], hasher.VerifyCalls);
        Assert.Null(issuer.UserId);
    }

    [Fact]
    public async Task Too_long_email_is_treated_as_malformed_with_one_verification()
    {
        var result = await CreateHandler().Handle(new SignIn(new string('a', 300) + "@example.com", Password), default);

        Assert.Same(IdentityErrors.InvalidCredentials, result.Exception);
        Assert.Equal([hasher.DummyHash], hasher.VerifyCalls);
    }

    [Theory]
    [InlineData(null, Password, "email")]
    [InlineData("", Password, "email")]
    [InlineData("   ", Password, "email")]
    [InlineData(StoredEmail, null, "password")]
    [InlineData(StoredEmail, "", "password")]
    [InlineData("nobody@example.com", null, "password")]
    public async Task Missing_fields_return_a_validation_error_without_verifying(string? email, string? password, string field)
    {
        var result = await CreateHandler().Handle(new SignIn(email, password), default);

        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.validation.sign_in_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[IdentityException.FieldErrorsDataKey]);
        Assert.Equal([field], fields.Keys);
        Assert.Empty(hasher.VerifyCalls);
    }

    [Theory]
    [InlineData(StoredEmail)]
    [InlineData("nobody@example.com")]
    [InlineData("not-an-email")]
    public async Task Password_over_128_characters_is_a_validation_error_whether_or_not_the_email_exists(string email)
    {
        var result = await CreateHandler().Handle(new SignIn(email, new string('a', 129)), default);

        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.validation.sign_in_invalid", error.Code);
        Assert.Empty(hasher.VerifyCalls);
        Assert.Equal(0, users.Lookups);
    }

    [Fact]
    public async Task Password_of_exactly_128_characters_reaches_verification()
    {
        await CreateHandler().Handle(new SignIn(StoredEmail, new string('a', 128)), default);

        Assert.Equal(1, hasher.VerifyCalls.Count);
    }

    [Fact]
    public void Command_and_result_to_string_do_not_expose_credentials_or_tokens()
    {
        var command = new SignIn(StoredEmail, Password).ToString();
        var signedIn = new SignedIn(new AccessToken("secret.jwt.value", Expiry)).ToString();

        Assert.DoesNotContain(Password, command);
        Assert.DoesNotContain(StoredEmail, command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret.jwt.value", signedIn);
        Assert.DoesNotContain("secret.jwt.value", new AccessToken("secret.jwt.value", Expiry).ToString());
    }

    [Fact]
    public async Task Logs_never_contain_the_password_email_or_token()
    {
        await CreateHandler().Handle(new SignIn(StoredEmail, Password), default);
        await CreateHandler().Handle(new SignIn(StoredEmail, Password + "x"), default);
        await CreateHandler().Handle(new SignIn("nobody@example.com", Password), default);
        await CreateHandler().Handle(new SignIn(null, null), default);

        var text = logs.All();
        Assert.NotEmpty(logs.Entries);
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("ana.silva", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nobody", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token-value", text);
    }

    [Fact]
    public async Task Counter_and_histogram_are_tagged_by_outcome_only()
    {
        using var listener = new SignInListener(meterFactory);

        await CreateHandler().Handle(new SignIn(StoredEmail, Password), default);
        await CreateHandler().Handle(new SignIn(StoredEmail, "wrong"), default);
        await CreateHandler().Handle(new SignIn("nobody@example.com", Password), default);
        await CreateHandler().Handle(new SignIn(null, Password), default);

        Assert.Equal(
            [("success", 1L), ("invalid_credentials", 1L), ("invalid_credentials", 1L), ("invalid", 1L)],
            listener.Counts.Select(count => (count.Outcome, count.Value)));
        Assert.Equal(4, listener.Durations.Count);
        Assert.All(listener.Durations, duration => Assert.True(duration >= 0));
        Assert.All(listener.TagKeys, keys => Assert.Equal(["outcome"], keys));
    }

    private sealed class CountingHasher : IPasswordHasher
    {
        public List<string> VerifyCalls { get; } = [];

        public string DummyHash => "dummy-hash";

        public string Hash(string password) => "hashed:" + password;

        public bool Verify(string passwordHash, string password)
        {
            VerifyCalls.Add(passwordHash);
            return passwordHash == "hashed:" + password;
        }
    }

    private sealed class FakeUsers : IUserRepository
    {
        public User? Stored { get; set; }

        public int Lookups { get; private set; }

        public void Add(User user) => throw new NotSupportedException();

        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<User?>(null);

        public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken)
        {
            Lookups++;
            return Task.FromResult(Stored is not null && Stored.Email == email ? Stored : null);
        }
    }

    private sealed class FakeIssuer : IAccessTokenIssuer
    {
        public Guid? UserId { get; private set; }

        public IReadOnlyCollection<Role>? Roles { get; private set; }

        public AccessToken Issue(Guid userId, IReadOnlyCollection<Role> roles)
        {
            UserId = userId;
            Roles = roles;
            return new AccessToken("token-value", Expiry);
        }
    }

    private sealed class SignInListener : IDisposable
    {
        private readonly MeterListener listener = new();

        public SignInListener(IMeterFactory meterFactory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Name is "slotify.identity.sign_ins" or "slotify.identity.sign_in.duration")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, value, tags, _) => { Record(tags, out var outcome); Counts.Add((outcome, value)); });
            listener.SetMeasurementEventCallback<double>((_, value, tags, _) => { Record(tags, out _); Durations.Add(value); });
            listener.Start();
        }

        public List<(string Outcome, long Value)> Counts { get; } = [];

        public List<double> Durations { get; } = [];

        public List<string[]> TagKeys { get; } = [];

        public void Dispose() => listener.Dispose();

        private void Record(ReadOnlySpan<KeyValuePair<string, object?>> tags, out string outcome)
        {
            outcome = "";
            var keys = new List<string>();
            foreach (var tag in tags)
            {
                keys.Add(tag.Key);
                if (tag.Key == "outcome")
                {
                    outcome = (string)tag.Value!;
                }
            }

            TagKeys.Add([.. keys]);
        }
    }
}
