using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OperationResult;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;
using Slotify.Identity.Infrastructure;

namespace Slotify.Identity.Tests;

public class SignInHandlerTests
{
    private const string Password = "Tr0ub4dor&3-horse";

    private const string StoredEmail = "ana.silva@example.com";

    private const string Client = "203.0.113.1";

    private static readonly DateTimeOffset Expiry = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly CountingHasher hasher = new();
    private readonly FakeUsers users = new();
    private readonly FakeIssuer issuer = new();
    private readonly ControllableClock clock = new(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private readonly SignInAttemptLimiter limiter;

    public SignInHandlerTests()
    {
        limiter = NewLimiter();
        users.Stored = User.Register(Email.Create(StoredEmail).TryGetValue(out var email) ? email : throw new InvalidOperationException(), "hashed:" + Password);
    }

    private SignInHandler CreateHandler() => new(
        users,
        hasher,
        issuer,
        limiter,
        new IdentityMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<SignInHandler>());

    [Fact]
    public async Task Correct_credentials_issue_a_token_for_the_user_and_its_roles()
    {
        var result = await CreateHandler().Handle(new SignIn("  Ana.Silva@Example.com ", Password, Client), default);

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
        var result = await CreateHandler().Handle(new SignIn(StoredEmail, Password + "x", Client), default);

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
        var result = await CreateHandler().Handle(new SignIn(email, Password, Client), default);

        Assert.Same(IdentityErrors.InvalidCredentials, result.Exception);
        Assert.Equal([hasher.DummyHash], hasher.VerifyCalls);
        Assert.Null(issuer.UserId);
    }

    [Fact]
    public async Task Too_long_email_is_treated_as_malformed_with_one_verification()
    {
        var result = await CreateHandler().Handle(new SignIn(new string('a', 300) + "@example.com", Password, Client), default);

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
        var result = await CreateHandler().Handle(new SignIn(email, password, Client), default);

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
        var result = await CreateHandler().Handle(new SignIn(email, new string('a', 129), Client), default);

        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.validation.sign_in_invalid", error.Code);
        Assert.Empty(hasher.VerifyCalls);
        Assert.Equal(0, users.Lookups);
    }

    [Fact]
    public async Task Password_of_exactly_128_characters_reaches_verification()
    {
        await CreateHandler().Handle(new SignIn(StoredEmail, new string('a', 128), Client), default);

        Assert.Equal(1, hasher.VerifyCalls.Count);
    }

    [Fact]
    public void Command_and_result_to_string_do_not_expose_credentials_or_tokens()
    {
        var command = new SignIn(StoredEmail, Password, Client).ToString();
        var signedIn = new SignedIn(new AccessToken("secret.jwt.value", Expiry)).ToString();

        Assert.DoesNotContain(Password, command);
        Assert.DoesNotContain(StoredEmail, command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret.jwt.value", signedIn);
        Assert.DoesNotContain("secret.jwt.value", new AccessToken("secret.jwt.value", Expiry).ToString());
    }

    [Fact]
    public async Task Logs_never_contain_the_password_email_or_token()
    {
        await CreateHandler().Handle(new SignIn(StoredEmail, Password, Client), default);
        await CreateHandler().Handle(new SignIn(StoredEmail, Password + "x", Client), default);
        await CreateHandler().Handle(new SignIn("nobody@example.com", Password, Client), default);
        await CreateHandler().Handle(new SignIn(null, null, Client), default);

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

        await CreateHandler().Handle(new SignIn(StoredEmail, Password, Client), default);
        await CreateHandler().Handle(new SignIn(StoredEmail, "wrong", Client), default);
        await CreateHandler().Handle(new SignIn("nobody@example.com", Password, Client), default);
        await CreateHandler().Handle(new SignIn(null, Password, Client), default);

        Assert.Equal(
            [("success", 1L), ("invalid_credentials", 1L), ("invalid_credentials", 1L), ("invalid", 1L)],
            listener.Counts.Select(count => (count.Outcome, count.Value)));
        Assert.Equal(4, listener.Durations.Count);
        Assert.All(listener.Durations, duration => Assert.True(duration >= 0));
        Assert.All(listener.TagKeys, keys => Assert.Equal(["outcome"], keys));
    }

    private SignInAttemptLimiter NewLimiter(int maxFailedAttempts = 5) => new(
        Options.Create(new SignInBlockOptions { MaxFailedAttempts = maxFailedAttempts }),
        clock,
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<SignInAttemptLimiter>());

    private async Task<Result<SignedIn>> Attempt(string? email, string password, string client = Client) =>
        await CreateHandler().Handle(new SignIn(email, password, client), default);

    private async Task FailFiveTimes(string email = StoredEmail, string client = Client)
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(IdentityErrors.InvalidCredentials, (await Attempt(email, "wrong", client)).Exception);
        }
    }

    private static void AssertBlocked(Result<SignedIn> result, TimeSpan retryAfter)
    {
        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.rate_limited.sign_in_blocked", error.Code);
        Assert.Equal("rate_limited", error.Category);
        Assert.Equal(retryAfter, error.Data[IdentityException.RetryAfterDataKey]);
    }

    [Fact]
    public async Task After_five_failures_further_attempts_are_blocked_even_with_the_correct_password()
    {
        await FailFiveTimes();

        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(15));
        Assert.Null(issuer.UserId);
    }

    [Fact]
    public async Task The_block_ends_by_itself_and_refused_attempts_do_not_extend_it()
    {
        await FailFiveTimes();

        clock.Now += TimeSpan.FromMinutes(10);
        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(5));
        clock.Now += TimeSpan.FromMinutes(4);
        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(1));
        clock.Now += TimeSpan.FromMinutes(1);

        Assert.True((await Attempt(StoredEmail, Password)).IsSuccess);
    }

    [Fact]
    public async Task A_new_window_starts_after_the_old_one_ends()
    {
        await FailFiveTimes();
        clock.Now += TimeSpan.FromMinutes(15);

        await FailFiveTimes();

        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task The_same_email_from_another_client_is_not_blocked()
    {
        await FailFiveTimes();

        Assert.True((await Attempt(StoredEmail, Password, "203.0.113.2")).IsSuccess);
        Assert.IsType<IdentityException>((await Attempt(StoredEmail, Password)).Exception);
    }

    [Fact]
    public async Task Another_email_from_the_same_client_is_not_blocked()
    {
        await FailFiveTimes();

        Assert.Same(IdentityErrors.InvalidCredentials, (await Attempt("nobody@example.com", Password)).Exception);
    }

    [Fact]
    public async Task A_successful_sign_in_clears_the_count_for_that_email_and_client()
    {
        for (var i = 0; i < 4; i++)
        {
            await Attempt(StoredEmail, "wrong");
        }

        Assert.True((await Attempt(StoredEmail, Password)).IsSuccess);
        await FailFiveTimes();

        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task A_successful_sign_in_does_not_clear_the_count_of_another_client()
    {
        for (var i = 0; i < 4; i++)
        {
            await Attempt(StoredEmail, "wrong", "203.0.113.2");
        }

        Assert.True((await Attempt(StoredEmail, Password)).IsSuccess);
        await Attempt(StoredEmail, "wrong", "203.0.113.2");

        AssertBlocked(await Attempt(StoredEmail, Password, "203.0.113.2"), TimeSpan.FromMinutes(15));
    }

    [Theory]
    [InlineData(StoredEmail)]
    [InlineData("nobody@example.com")]
    [InlineData("not-an-email")]
    public async Task Existing_unknown_and_malformed_emails_are_blocked_after_the_same_number_of_attempts_with_the_same_error(string email)
    {
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(IdentityErrors.InvalidCredentials, (await Attempt(email, Password + "x")).Exception);
        }

        var blocked = await Attempt(email, Password);

        AssertBlocked(blocked, TimeSpan.FromMinutes(15));
        Assert.Equal("Too many failed sign-in attempts. Try again later.", blocked.Exception!.Message);
    }

    [Fact]
    public async Task A_blocked_attempt_runs_no_user_lookup_and_no_password_verification()
    {
        await FailFiveTimes();
        var lookups = users.Lookups;
        var verifications = hasher.VerifyCalls.Count;

        await Attempt(StoredEmail, Password);
        await Attempt(StoredEmail, "wrong");

        Assert.Equal(lookups, users.Lookups);
        Assert.Equal(verifications, hasher.VerifyCalls.Count);
    }

    [Fact]
    public async Task Blocked_attempts_for_a_malformed_email_run_no_verification()
    {
        for (var i = 0; i < 5; i++)
        {
            await Attempt("not-an-email", Password);
        }

        var verifications = hasher.VerifyCalls.Count;
        await Attempt("not-an-email", Password);

        Assert.Equal(verifications, hasher.VerifyCalls.Count);
    }

    [Fact]
    public async Task Many_parallel_wrong_attempts_run_at_most_five_verifications()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => Task.Run(() => Attempt(StoredEmail, "wrong"))));

        Assert.Equal(5, hasher.VerifyCalls.Count);
        Assert.Equal(5, results.Count(result => ReferenceEquals(result.Exception, IdentityErrors.InvalidCredentials)));
        Assert.Equal(55, results.Count(result => result.Exception is IdentityException { Code: "identity.rate_limited.sign_in_blocked" }));
    }

    [Fact]
    public async Task Letter_case_and_surrounding_spaces_do_not_give_extra_attempts()
    {
        string[] variants = [StoredEmail, "ANA.SILVA@EXAMPLE.COM", "  ana.silva@example.com", "Ana.Silva@Example.com  ", "\tANA.silva@example.com \n"];
        foreach (var variant in variants)
        {
            await Attempt(variant, "wrong");
        }

        AssertBlocked(await Attempt(" Ana.SILVA@example.com ", Password), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task Case_and_spaces_of_a_malformed_email_do_not_give_extra_attempts()
    {
        string[] variants = ["Not-An-Email", " not-an-email", "NOT-AN-EMAIL ", "not-an-email", " Not-an-Email "];
        foreach (var variant in variants)
        {
            await Attempt(variant, "wrong");
        }

        AssertBlocked(await Attempt("not-an-EMAIL", "wrong"), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_before_an_attempt_is_counted()
    {
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal("identity.validation.sign_in_invalid", ((IdentityException)(await Attempt(StoredEmail, "")).Exception!).Code);
        }

        Assert.True((await Attempt(StoredEmail, Password)).IsSuccess);
    }

    [Fact]
    public async Task An_attempt_that_ends_in_a_technical_error_still_counts()
    {
        users.Failure = new InvalidOperationException("database down");
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Attempt(StoredEmail, Password));
        }

        users.Failure = null;

        AssertBlocked(await Attempt(StoredEmail, Password), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task The_blocked_outcome_is_counted_with_the_outcome_tag_only()
    {
        using var listener = new SignInListener(meterFactory);
        await FailFiveTimes();

        await Attempt(StoredEmail, Password);

        Assert.Equal(("blocked", 1L), listener.Counts[^1]);
        Assert.Equal(5, listener.Counts.Count(count => count.Outcome == "invalid_credentials"));
        Assert.All(listener.TagKeys, keys => Assert.Equal(["outcome"], keys));
    }

    [Fact]
    public async Task Blocking_logs_never_contain_the_email_the_client_or_the_password()
    {
        await FailFiveTimes();
        await Attempt(StoredEmail, Password);
        await Attempt("someone.else@example.com", Password, "198.51.100.77");

        var text = logs.All();
        Assert.Contains("blocked", text);
        Assert.DoesNotContain("ana.silva", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("someone.else", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Client, text);
        Assert.DoesNotContain("198.51.100.77", text);
        Assert.DoesNotContain(Password, text);
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_email_the_client_key_or_the_password()
    {
        var text = new SignIn(StoredEmail, Password, Client).ToString();

        Assert.DoesNotContain(StoredEmail, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Client, text);
        Assert.DoesNotContain(Password, text);
    }

    private sealed class CountingHasher : IPasswordHasher
    {
        private readonly List<string> verifyCalls = [];

        public List<string> VerifyCalls
        {
            get
            {
                lock (verifyCalls)
                {
                    return [.. verifyCalls];
                }
            }
        }

        public string DummyHash => "dummy-hash";

        public string Hash(string password) => "hashed:" + password;

        public bool Verify(string passwordHash, string password)
        {
            lock (verifyCalls)
            {
                verifyCalls.Add(passwordHash);
            }

            return passwordHash == "hashed:" + password;
        }
    }

    private sealed class FakeUsers : IUserRepository
    {
        public User? Stored { get; set; }

        private int lookups;

        public int Lookups => Volatile.Read(ref lookups);

        public void Add(User user) => throw new NotSupportedException();

        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<User?>(null);

        public Exception? Failure { get; set; }

        public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref lookups);
            if (Failure is not null)
            {
                throw Failure;
            }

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
