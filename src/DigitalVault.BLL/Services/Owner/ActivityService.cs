using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Services.Owner;

public static class PagingRules
{
    public const int MaxPage = 100_000;
    public const int MaxPageSize = 100;

    public static void Validate(int page, int pageSize)
    {
        if (page is < 1 or > MaxPage || pageSize is < 1 or > MaxPageSize)
        {
            throw new ValidationException("One or more validation errors occurred.", new Dictionary<string, string[]>
            {
                ["page"] = [$"Page must be between 1 and {MaxPage} and page size between 1 and {MaxPageSize}."],
            });
        }
    }
}

public sealed class ActivityService : IActivityService
{
    private readonly IAuditLogRepository _audit;
    private readonly IVaultRepository _vaults;
    private readonly ICurrentUser _currentUser;

    public ActivityService(IAuditLogRepository audit, IVaultRepository vaults, ICurrentUser currentUser)
    {
        _audit = audit;
        _vaults = vaults;
        _currentUser = currentUser;
    }

    public async Task<PagedResult<ActivityEntryDto>> GetMyActivityAsync(int page, int pageSize, CancellationToken ct = default)
    {
        var userId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        var rows = await _audit.GetUserPageAsync(userId, page, pageSize, ct);
        var items = rows.Items
            .Select(r => new ActivityEntryDto(r.LogId, r.Timestamp, r.Action, r.EntityType, r.EntityId, r.Result, r.IpAddress, r.EntityName))
            .ToList();
        return new PagedResult<ActivityEntryDto>(items, page, pageSize, rows.TotalCount);
    }

    public async Task<PagedResult<AccessLogEntryDto>> GetVaultAccessLogAsync(
        int vaultId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        var fromUtc = ToUtc(from);
        var toUtc = ToUtc(to);
        if (fromUtc is not null && toUtc is not null && fromUtc > toUtc)
        {
            throw new ValidationException("One or more validation errors occurred.", new Dictionary<string, string[]>
            {
                ["from"] = ["'from' must not be later than 'to'."],
            });
        }

        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();
        var rows = await _audit.GetVaultAccessPageAsync(vaultId, ownerId, fromUtc, toUtc, page, pageSize, ct);
        var items = rows.Items
            .Select(r => new AccessLogEntryDto(r.LogId, r.Timestamp, r.Action, r.EntityType, r.EntityId, r.Result, r.ActorUserId, r.ActorName, r.EntityName))
            .ToList();
        return new PagedResult<AccessLogEntryDto>(items, page, pageSize, rows.TotalCount);
    }

    /// <summary>Npgsql only accepts Kind=Utc: a value without offset is taken as UTC.</summary>
    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Utc } v => v,
        { Kind: DateTimeKind.Local } v => v.ToUniversalTime(),
        var v => DateTime.SpecifyKind(v.Value, DateTimeKind.Utc),
    };
}

public sealed class OwnerHandoverService : IOwnerHandoverService
{
    private readonly IOwnerHandoverRepository _handovers;
    private readonly IVaultRepository _vaults;
    private readonly ICurrentUser _currentUser;

    public OwnerHandoverService(IOwnerHandoverRepository handovers, IVaultRepository vaults, ICurrentUser currentUser)
    {
        _handovers = handovers;
        _vaults = vaults;
        _currentUser = currentUser;
    }

    public async Task<VaultExecutorDto> GetVaultExecutorAsync(int vaultId, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        _ = await _vaults.GetOwnedAsync(vaultId, ownerId, ct) ?? throw new NotFoundException();

        var rows = await _handovers.GetExecutorAssignmentsAsync(vaultId, ct);
        var open = DigitalVault.DAL.Enums.StatusSets.OpenExecutorAssignment;
        var current = rows.FirstOrDefault(r => open.Contains(r.Status));
        var history = rows.Where(r => !ReferenceEquals(r, current)).Select(ToDto).ToList();
        return new VaultExecutorDto(current is null ? null : ToDto(current), history);
    }

    public async Task<PagedResult<OwnerHandoverCaseDto>> ListCasesAsync(int page, int pageSize, CancellationToken ct = default)
    {
        var ownerId = _currentUser.RequireUserId();
        PagingRules.Validate(page, pageSize);
        var rows = await _handovers.GetOwnerRequestsPageAsync(ownerId, page, pageSize, ct);
        var items = rows.Items
            .Select(r => new OwnerHandoverCaseDto(r.RequestId, r.VaultId, r.VaultName, r.RequestType.ToString(), r.Status.ToString(),
                r.InitiatedAt, r.SubmittedAt, r.CompletedAt))
            .ToList();
        return new PagedResult<OwnerHandoverCaseDto>(items, page, pageSize, rows.TotalCount);
    }

    private static ExecutorAssignmentDto ToDto(ExecutorAssignmentRow r)
        => new(r.AssignmentId, r.ExecutorId, r.ExecutorName, r.Method.ToString(), r.Status.ToString(), r.AssignedAt, r.RespondedAt, r.EndedAt);
}
