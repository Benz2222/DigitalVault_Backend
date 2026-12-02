using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.DAL.Repositories.Implementations;

internal sealed class AuditLogRepository : IAuditLogRepository
{
    private readonly AppDbContext _context;

    public AuditLogRepository(AppDbContext context)
    {
        _context = context;
    }

    public void Add(AuditLog entry) => _context.AuditLogs.Add(entry);
}
