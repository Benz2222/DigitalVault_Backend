namespace DigitalVault.BLL.Common;

/// <summary>Source of random decisions; CSPRNG in production, injectable in tests.</summary>
public interface IRandomProvider
{
    /// <summary>Returns a random integer in [minInclusive, maxExclusive).</summary>
    int NextInt(int minInclusive, int maxExclusive);
}
