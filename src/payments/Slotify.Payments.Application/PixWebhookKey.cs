using System.Text;

namespace Slotify.Payments.Application;

public sealed class PixWebhookKey(string secret)
{
    internal byte[] Bytes { get; } = Encoding.UTF8.GetBytes(secret);
}
