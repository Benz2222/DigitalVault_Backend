using DigitalVault.DAL.Entities;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>One audit row as the actor sees it (own activity).</summary>
public sealed record ActivityRow(long LogId, DateTime Timestamp, string Action, string? EntityType, int? EntityId, string Result, string? IpAddress, string? EntityName = null);

/// <summary>One audit row about a vault; the actor's name only (no email, no IP address of other people).</summary>
public sealed record VaultAccessRow(long LogId, DateTime Timestamp, string Action, string? EntityType, int? EntityId, string Result, int? ActorUserId, string? ActorName, string? EntityName = null);

/// <summary>Audit log is append-only: entries can only be added, within the caller unit of work. Reads are scoped by the caller.</summary>
public interface IAuditLogRepository
{
    void Add(AuditLog entry);

    /// <summary>Rows whose actor is <paramref name="userId"/>, newest first. <c>EntityName</c> is resolved in batch and only for entities owned by <paramref name="userId"/> (else null).</summary>
    Task<PagedRows<ActivityRow>> GetUserPageAsync(int userId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>
    /// Rows about the vault, its assets (any status), their documents and allocations, newest first. The caller must have
    /// checked that <paramref name="ownerId"/> owns the vault. <c>EntityName</c> is resolved in batch, scoped to <paramref name="ownerId"/> (else null). <paramref name="fromUtc"/>/<paramref name="toUtc"/> are inclusive UTC bounds.
    /// </summary>
    Task<PagedRows<VaultAccessRow>> GetVaultAccessPageAsync(int vaultId, int ownerId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct = default);
}
