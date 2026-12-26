namespace Slotify.Architecture.Tests;

public class PixWebhookSignerSourceTests
{
    [Fact]
    public void Webhook_signature_is_compared_in_constant_time()
    {
        var source = File.ReadAllText(Path.Combine(
            SolutionFiles.Root, "src", "payments", "Slotify.Payments.Application", "PixWebhookSigner.cs"));

        Assert.Contains("CryptographicOperations.FixedTimeEquals(", source);
        Assert.DoesNotContain("SequenceEqual", source);
    }
}
