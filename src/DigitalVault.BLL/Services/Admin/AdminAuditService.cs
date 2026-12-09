using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Admin;

public sealed class AdminAuditService : IAdminAuditService
{
    private readonly IAdminGovernanceRepository _gov;

    public AdminAuditService(IAdminGovernanceRepository gov)
    {
        _gov = gov;
    }

    public async Task<PagedResult<AdminAuditLogDto>> ListAuditLogsAsync(
        int? actorUserId,
        string? action,
        string? entityType,
        int? entityId,
        string? outcome,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["from"] = ["Start timestamp must not exceed end timestamp."] });
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var rows = await _gov.ListAuditLogsAsync(
            actorUserId,
            action,
            entityType,
            entityId,
            outcome,
            fromUtc?.ToUniversalTime(),
            toUtc?.ToUniversalTime(),
            safePage,
            safeSize,
            ct);

        var dtos = rows.Items.Select(MapRow).ToList();
        return new PagedResult<AdminAuditLogDto>(dtos, safePage, safeSize, rows.TotalCount);
    }

    public async Task<AdminAuditLogDto> GetAuditLogAsync(long logId, CancellationToken ct = default)
    {
        var row = await _gov.GetAuditLogByIdAsync(logId, ct)
            ?? throw new NotFoundException("Audit log entry not found.");
        return MapRow(row);
    }

    private static AdminAuditLogDto MapRow(AdminAuditLogRow row)
        => new(
            row.LogId,
            row.UserId,
            row.ActorName,
            row.ActorEmail,
            row.Timestamp,
            row.Action,
            row.EntityType,
            row.EntityId,
            row.Result,
            row.IpAddress,
            row.EntityName,
            row.Details);
}
