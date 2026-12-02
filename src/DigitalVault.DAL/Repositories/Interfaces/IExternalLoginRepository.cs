using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

public interface IExternalLoginRepository
{
    /// <summary>Link for a provider identity (matched by subject), or null.</summary>
    Task<ExternalLogin?> GetBySubjectAsync(string provider, string providerSubject, CancellationToken ct = default);

    /// <summary>The link of a user for a provider, or null.</summary>
    Task<ExternalLogin?> GetForUserAsync(int userId, string provider, CancellationToken ct = default);

    void Add(ExternalLogin link);
}
