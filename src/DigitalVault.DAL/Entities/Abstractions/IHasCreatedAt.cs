namespace DigitalVault.DAL.Entities;

/// <summary>Creation timestamp (UTC), set by the SaveChanges hook when left at default; immutable afterwards.</summary>
public interface IHasCreatedAt
{
    DateTime CreatedAt { get; set; }
}
