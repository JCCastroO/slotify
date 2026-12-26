namespace Slotify.Payments.Application;

public interface IPixProvider
{
    PixCharge NewCharge();
}

public sealed record PixCharge(string Txid, string PixCode);
