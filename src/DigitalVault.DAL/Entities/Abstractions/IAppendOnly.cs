namespace DigitalVault.DAL.Entities;

/// <summary>Marker for entities that may only be inserted; update/delete is rejected by the SaveChanges hook.</summary>
public interface IAppendOnly
{
}
