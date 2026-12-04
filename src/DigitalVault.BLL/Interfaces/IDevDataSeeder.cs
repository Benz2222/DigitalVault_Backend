namespace DigitalVault.BLL.Interfaces;

/// <summary>Idempotent development seed service; invoked only in Development when enabled.</summary>
public interface IDevDataSeeder
{
    Task SeedAsync(CancellationToken ct = default);
}
