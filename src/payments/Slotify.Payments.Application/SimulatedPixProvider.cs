using System.Security.Cryptography;

namespace Slotify.Payments.Application;

internal sealed class SimulatedPixProvider : IPixProvider
{
    public PixCharge NewCharge()
    {
        var txid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return new PixCharge(txid, $"SIMULATED-PIX-{txid}");
    }
}
