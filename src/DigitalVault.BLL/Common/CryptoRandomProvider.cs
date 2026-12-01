using System.Security.Cryptography;

namespace DigitalVault.BLL.Common;

public sealed class CryptoRandomProvider : IRandomProvider
{
    public int NextInt(int minInclusive, int maxExclusive)
        => RandomNumberGenerator.GetInt32(minInclusive, maxExclusive);
}
