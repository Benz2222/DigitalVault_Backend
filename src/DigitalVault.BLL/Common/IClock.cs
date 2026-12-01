namespace DigitalVault.BLL.Common;

/// <summary>Source of the current UTC time (never use DateTime.Now in business logic).</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}
