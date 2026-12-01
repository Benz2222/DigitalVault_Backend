namespace DigitalVault.DAL.Entities;

/// <summary>Last-modification timestamp (UTC), maintained by the SaveChanges hook.</summary>
public interface IHasUpdatedAt
{
    DateTime UpdatedAt { get; set; }
}
