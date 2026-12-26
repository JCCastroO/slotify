using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Application;

internal sealed record PixWebhookSignature(string Timestamp, string Signature);

internal sealed class PixWebhookSigner(
    PixWebhookKey key,
    TimeProvider timeProvider,
    PaymentsMetrics metrics,
    ILogger<PixWebhookSigner> logger) : IPixWebhookVerifier
{
    public const string TimestampHeader = IPixWebhookVerifier.TimestampHeader;

    public const string SignatureHeader = IPixWebhookVerifier.SignatureHeader;

    public const string MissingHeaderReason = "missing_header";

    public const string MalformedHeaderReason = "malformed_header";

    public const string StaleTimestampReason = "stale_timestamp";

    public const string BadSignatureReason = "bad_signature";

    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    private const int SignatureLength = HMACSHA256.HashSizeInBytes * 2;

    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");

    public PixWebhookSignature Sign(ReadOnlySpan<byte> rawBody)
    {
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return new PixWebhookSignature(timestamp, Convert.ToHexStringLower(Compute(timestamp, rawBody)));
    }

    public Result Verify(
        IReadOnlyList<string?> timestampValues,
        IReadOnlyList<string?> signatureValues,
        ReadOnlySpan<byte> rawBody)
    {
        if (timestampValues.Count == 0 || signatureValues.Count == 0)
        {
            return Reject(MissingHeaderReason);
        }

        if (timestampValues.Count != 1
            || signatureValues.Count != 1
            || timestampValues[0] is not { } timestamp
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || signatureValues[0] is not { Length: SignatureLength } signature
            || signature.AsSpan().ContainsAnyExcept(LowerHex))
        {
            return Reject(MalformedHeaderReason);
        }

        var skew = (timeProvider.GetUtcNow() - DateTimeOffset.UnixEpoch).TotalSeconds - seconds;
        if (Math.Abs(skew) > Tolerance.TotalSeconds)
        {
            return Reject(StaleTimestampReason);
        }

        return CryptographicOperations.FixedTimeEquals(Compute(timestamp, rawBody), Convert.FromHexString(signature))
            ? Result.Success()
            : Reject(BadSignatureReason);
    }

    private byte[] Compute(string timestamp, ReadOnlySpan<byte> rawBody)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.Bytes);
        hmac.AppendData(Encoding.ASCII.GetBytes($"{timestamp}."));
        hmac.AppendData(rawBody);
        return hmac.GetHashAndReset();
    }

    private Result Reject(string reason)
    {
        metrics.WebhookRejected(reason);
        logger.LogInformation("Webhook signature rejected with reason {Reason}", reason);
        return Result.Error(PaymentsErrors.InvalidSignature);
    }
}
