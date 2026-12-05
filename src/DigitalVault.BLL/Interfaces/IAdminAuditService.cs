using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.Interfaces;

public interface IAdminAuditService
{
    Task<PagedResult<AdminAuditLogDto>> ListAuditLogsAsync(
        int? actorUserId,
        string? action,
        string? entityType,
        int? entityId,
        string? outcome,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<AdminAuditLogDto> GetAuditLogAsync(long logId, CancellationToken ct = default);
}
