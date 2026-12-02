using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Audit log is append-only: entries can only be added, within the caller unit of work.</summary>
public interface IAuditLogRepository
{
    void Add(AuditLog entry);
}
