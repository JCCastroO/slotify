using OperationResult;

namespace Slotify.Payments.Application;

public interface IPixWebhookVerifier
{
    public const string TimestampHeader = "X-Timestamp";

    public const string SignatureHeader = "X-Signature";

    Result Verify(
        IReadOnlyList<string?> timestampValues,
        IReadOnlyList<string?> signatureValues,
        ReadOnlySpan<byte> rawBody);
}
