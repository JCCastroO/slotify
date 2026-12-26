using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Time.Testing;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Tests;

public sealed class PixWebhookSignerTests : IDisposable
{
    private const string Secret = ApiFactory.TestWebhookSecret;

    private const long Now = 1_767_225_600;

    private const string KnownBody = """{"eventId":"evt-1","amountInCents":1501}""";

    private const string KnownSignature = "14f92b4729f133d912d8841bba7efc91253e4b097b8cc0d7a0223fd880d11e53";

    private static readonly byte[] Body = Encoding.UTF8.GetBytes(KnownBody);

    private readonly ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    private readonly FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeSeconds(Now));

    private readonly PixWebhookSigner signer;

    private readonly MetricCollector<long> rejected;

    public PixWebhookSignerTests()
    {
        var factory = services.GetRequiredService<IMeterFactory>();
        signer = new PixWebhookSigner(
            new PixWebhookKey(Secret),
            time,
            new PaymentsMetrics(factory),
            NullLogger<PixWebhookSigner>.Instance);
        rejected = new MetricCollector<long>(factory, "Slotify.Payments", "slotify.payments.webhooks_rejected");
    }

    public void Dispose()
    {
        rejected.Dispose();
        services.Dispose();
    }

    [Fact]
    public void A_signature_computed_outside_the_application_passes()
    {
        var result = signer.Verify(Header(Now), new StringValues(KnownSignature), Body);

        Assert.True(result.IsSuccess);
        Assert.Empty(rejected.GetMeasurementSnapshot());
    }

    [Fact]
    public void Sign_produces_the_lower_case_hex_hmac_of_timestamp_dot_raw_body()
    {
        var expected = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(Secret),
            Encoding.UTF8.GetBytes($"{Now}.{KnownBody}"));

        var signed = signer.Sign(Body);

        Assert.Equal(Now.ToString(CultureInfo.InvariantCulture), signed.Timestamp);
        Assert.Equal(signed.Signature.ToLowerInvariant(), signed.Signature);
        Assert.True(CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signed.Signature)));
    }

    [Fact]
    public void What_is_signed_is_verified_over_the_exact_bytes()
    {
        byte[] body = [0xEF, 0xBB, 0xBF, 0x7B, 0xFF, 0x00, 0x7D, 0x0D, 0x0A];
        var signed = signer.Sign(body);

        var result = signer.Verify(new StringValues(signed.Timestamp), new StringValues(signed.Signature), body);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData("""{"eventId":"evt-1","amountInCents":1502}""")]
    [InlineData("""{"eventId":"evt-1", "amountInCents":1501}""")]
    [InlineData("""{"amountInCents":1501,"eventId":"evt-1"}""")]
    [InlineData("")]
    public void A_changed_body_is_rejected(string body)
    {
        var result = signer.Verify(Header(Now), new StringValues(KnownSignature), Encoding.UTF8.GetBytes(body));

        AssertRejected(result, "bad_signature");
    }

    [Fact]
    public void A_wrong_signature_is_rejected()
    {
        var wrong = KnownSignature[..^1] + (KnownSignature[^1] == '0' ? '1' : '0');

        AssertRejected(signer.Verify(Header(Now), new StringValues(wrong), Body), "bad_signature");
    }

    [Fact]
    public void A_signature_made_with_another_secret_is_rejected()
    {
        var other = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(new string('x', 32)),
            Encoding.UTF8.GetBytes($"{Now}.{KnownBody}")));

        AssertRejected(signer.Verify(Header(Now), new StringValues(other), Body), "bad_signature");
    }

    [Theory]
    [InlineData("1767225601")]
    [InlineData("01767225600")]
    public void A_changed_timestamp_text_is_rejected(string timestamp)
    {
        var result = signer.Verify(new StringValues(timestamp), new StringValues(KnownSignature), Body);

        AssertRejected(result, "bad_signature");
    }

    [Theory]
    [InlineData(-300_000)]
    [InlineData(0)]
    [InlineData(300_000)]
    public void A_timestamp_up_to_five_minutes_off_passes(int clockOffsetMilliseconds)
    {
        var signed = signer.Sign(Body);
        var verifier = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(Now).AddMilliseconds(clockOffsetMilliseconds));

        var result = SignerAt(verifier).Verify(new StringValues(signed.Timestamp), new StringValues(signed.Signature), Body);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(-301_000)]
    [InlineData(-300_001)]
    [InlineData(300_001)]
    [InlineData(301_000)]
    public void A_timestamp_more_than_five_minutes_off_is_rejected(int clockOffsetMilliseconds)
    {
        var signed = signer.Sign(Body);
        var verifier = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(Now).AddMilliseconds(clockOffsetMilliseconds));

        var result = SignerAt(verifier).Verify(new StringValues(signed.Timestamp), new StringValues(signed.Signature), Body);

        AssertRejected(result, "stale_timestamp");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9223372036854775807")]
    public void An_extreme_timestamp_is_stale(string timestamp)
    {
        var result = signer.Verify(new StringValues(timestamp), new StringValues(KnownSignature), Body);

        AssertRejected(result, "stale_timestamp");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void A_missing_header_is_rejected(bool hasTimestamp, bool hasSignature)
    {
        var result = signer.Verify(
            hasTimestamp ? Header(Now) : StringValues.Empty,
            hasSignature ? new StringValues(KnownSignature) : StringValues.Empty,
            Body);

        AssertRejected(result, "missing_header");
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1767225600")]
    [InlineData("+1767225600")]
    [InlineData(" 1767225600")]
    [InlineData("1767225600.0")]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("99999999999999999999")]
    public void A_malformed_timestamp_is_rejected(string timestamp)
    {
        var result = signer.Verify(new StringValues(timestamp), new StringValues(KnownSignature), Body);

        AssertRejected(result, "malformed_header");
    }

    [Theory]
    [InlineData("")]
    [InlineData("14f92b47")]
    [InlineData(KnownSignature + "00")]
    [InlineData("14F92B4729F133D912D8841BBA7EFC91253E4B097B8CC0D7A0223FD880D11E53")]
    [InlineData("zzf92b4729f133d912d8841bba7efc91253e4b097b8cc0d7a0223fd880d11e53")]
    [InlineData("sha256=" + KnownSignature)]
    public void A_malformed_signature_is_rejected(string signature)
    {
        var result = signer.Verify(Header(Now), new StringValues(signature), Body);

        AssertRejected(result, "malformed_header");
    }

    [Fact]
    public void A_repeated_timestamp_header_is_rejected()
    {
        var repeated = new StringValues([Now.ToString(CultureInfo.InvariantCulture), Now.ToString(CultureInfo.InvariantCulture)]);

        AssertRejected(signer.Verify(repeated, new StringValues(KnownSignature), Body), "malformed_header");
    }

    [Fact]
    public void A_repeated_signature_header_is_rejected()
    {
        var repeated = new StringValues([KnownSignature, KnownSignature]);

        AssertRejected(signer.Verify(Header(Now), repeated, Body), "malformed_header");
    }

    [Fact]
    public void The_error_is_the_fixed_unauthorized_one()
    {
        Assert.Equal("payments.unauthorized.invalid_signature", PaymentsErrors.InvalidSignature.Code);
        Assert.Equal("unauthorized", PaymentsErrors.InvalidSignature.Category);
    }

    private static StringValues Header(long timestamp) => new(timestamp.ToString(CultureInfo.InvariantCulture));

    private PixWebhookSigner SignerAt(TimeProvider clock) => new(
        new PixWebhookKey(Secret),
        clock,
        new PaymentsMetrics(services.GetRequiredService<IMeterFactory>()),
        NullLogger<PixWebhookSigner>.Instance);

    private void AssertRejected(OperationResult.Result result, string reason)
    {
        Assert.False(result.IsSuccess);
        Assert.Same(PaymentsErrors.InvalidSignature, result.Exception);
        var measurement = Assert.Single(rejected.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("reason", tag.Key);
        Assert.Equal(reason, tag.Value);
    }
}
