using System.Security.Cryptography;
using Interface.UseCases;

namespace UseCases.Cards;

/// <summary>SPEC-032: azar criptográfico del reparto de sobres. En pruebas se sustituye por un doble.</summary>
public sealed class CryptoCardRandom : ICardRandom
{
    public int Next(int maxExclusive) => RandomNumberGenerator.GetInt32(maxExclusive);
}
