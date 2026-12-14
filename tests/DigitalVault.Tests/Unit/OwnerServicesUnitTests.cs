using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Owner;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.Tests.Unit;

public sealed class OwnerServicesUnitTests
{
    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; set; } = utcNow;
    }

    private sealed class FakeCurrentUser(int? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId.HasValue;
        public int? UserId => userId;
        public Guid? SessionId => Guid.NewGuid();
        public IReadOnlyCollection<string> Roles { get; } = [RoleNames.Owner];
        public string? IpAddress => "127.0.0.1";
        public string? UserAgent => "unit-test";
    }

    private sealed class InlineTransactionManager : ITransactionManager
    {
        public bool HasActiveTransaction => false;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
        public Task ExecuteAsync(Func<CancellationToken, Task> operation, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
            => operation(ct);
        public Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
            => operation(ct);
    }

    private sealed class RecordingAuditService : IAuditService
    {
        public List<(string Action, int? UserId, bool Success, int? EntityId, string? EntityType)> Entries { get; } = [];
        public void Record(string action, int? userId, bool success, int? entityId = null, string? entityType = null)
            => Entries.Add((action, userId, success, entityId, entityType));
        public void Record(string action, int? userId, string result, string? entityType, int? entityId)
            => Entries.Add((action, userId, string.Equals(result, AuditResults.Success, StringComparison.OrdinalIgnoreCase), entityId, entityType));
    }

    private sealed class FakeProofOfLifeRepository : IProofOfLifeRepository
    {
        public ProofOfLife? Stored { get; set; }
        public Task<ProofOfLife?> GetAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Stored is not null && Stored.UserId == userId ? Stored : null);
        public Task<ProofOfLife?> GetForUpdateAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Stored is not null && Stored.UserId == userId ? Stored : null);
        public Task<ProofOfLife?> GetByUserIdAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Stored is not null && Stored.UserId == userId ? Stored : null);
        public Task<ProofOfLife?> GetByUserIdReadOnlyAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Stored is not null && Stored.UserId == userId ? Stored : null);
        public Task<List<ProofOfLife>> GetDueForReminderAsync(DateTime reminderCutoffUtc, DateTime cooldownCutoffUtc, int batchSize, CancellationToken ct = default) => Task.FromResult<List<ProofOfLife>>([]);
        public Task<List<ProofOfLife>> GetDueForWarningAsync(DateTime now, int batchSize, CancellationToken ct = default) => Task.FromResult<List<ProofOfLife>>([]);
        public Task<List<ProofOfLife>> GetOverdueForTriggerAsync(DateTime now, int batchSize, CancellationToken ct = default) => Task.FromResult<List<ProofOfLife>>([]);
        public Task<List<int>> GetOwnerIdsWithActiveVaultAndNoRowAsync(int batchSize, CancellationToken ct = default) => Task.FromResult<List<int>>([]);
        public void Add(ProofOfLife row) => Stored = row;
    }

    private sealed class FakeOwnerHandoverRepository : IOwnerHandoverRepository
    {
        public bool HasOpen { get; set; }
        public IReadOnlyList<ExecutorAssignmentRow> Assignments { get; set; } = [];
        public PagedRows<OwnerHandoverRow> Requests { get; set; } = new([], 0);

        public Task<bool> HasOpenHandoverAsync(int ownerId, CancellationToken ct = default) => Task.FromResult(HasOpen);
        public Task<IReadOnlyList<ExecutorAssignmentRow>> GetExecutorAssignmentsAsync(int vaultId, CancellationToken ct = default) => Task.FromResult(Assignments);
        public Task<PagedRows<OwnerHandoverRow>> GetOwnerRequestsPageAsync(int ownerId, int page, int pageSize, CancellationToken ct = default) => Task.FromResult(Requests);
    }

    private sealed class FakeAuditLogRepository : IAuditLogRepository
    {
        public DateTime? LastFrom { get; private set; }
        public DateTime? LastTo { get; private set; }
        public PagedRows<ActivityRow> UserRows { get; set; } = new([], 0);
        public PagedRows<VaultAccessRow> AccessRows { get; set; } = new([], 0);

        public void Add(AuditLog entry) { }
        public Task<PagedRows<ActivityRow>> GetUserPageAsync(int userId, int page, int pageSize, CancellationToken ct = default) => Task.FromResult(UserRows);
        public Task<PagedRows<VaultAccessRow>> GetVaultAccessPageAsync(int vaultId, int ownerId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct = default)
        {
            LastFrom = fromUtc;
            LastTo = toUtc;
            return Task.FromResult(AccessRows);
        }
    }

    private sealed class FakeVaultRepository : IVaultRepository
    {
        public VaultListItem? Owned { get; set; }
        public Task<VaultListItem?> GetOwnedAsync(int vaultId, int ownerId, CancellationToken ct = default)
            => Task.FromResult(Owned is not null && Owned.VaultId == vaultId ? Owned : null);
        public Task<PagedRows<VaultListItem>> GetPageAsync(int ownerId, IReadOnlyCollection<VaultStatus> statuses, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<byte[]?> GetHandoverInstructionsAsync(int vaultId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Vault?> GetOwnedForUpdateAsync(int vaultId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Vault?> GetOwnedWithOwnerAsync(int vaultId, int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Vault?> GetByIdWithOwnerAsync(int vaultId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Vault?> GetOwnedByNameAsync(int ownerId, string vaultName, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<Vault>> GetActiveVaultsByOwnerAsync(int ownerId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<BeneficiaryAssignment>> GetActiveAllocationsForVaultAsync(int vaultId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> HasOpenHandoverAsync(int vaultId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> IsOpenExecutorAsync(int vaultId, int userId, CancellationToken ct = default) => throw new NotImplementedException();
        public void Add(Vault vault) => throw new NotImplementedException();
        public void AddAsset(DigitalAsset asset) => throw new NotImplementedException();
        public void AddEncryptionKey(EncryptionKey key) => throw new NotImplementedException();
        public void AddBeneficiaryAssignment(BeneficiaryAssignment assignment) => throw new NotImplementedException();
        public void Touch(Vault vault) => throw new NotImplementedException();
    }

    [Fact]
    public async Task Given_NoProofOfLifeRow_When_GetAsync_Then_ReturnsDefaultsWithoutWriting()
    {
        var repo = new FakeProofOfLifeRepository();
        var sut = new ProofOfLifeService(repo, new FakeOwnerHandoverRepository(), new RecordingAuditService(),
            new InlineTransactionManager(), new FakeCurrentUser(10), new FixedClock(new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc)));

        var dto = await sut.GetAsync();

        Assert.Equal(90, dto.IntervalDays);
        Assert.Equal(30, dto.GraceDays);
        Assert.Null(dto.LastConfirmedAt);
        Assert.Null(dto.NextDueAt);
        Assert.Equal("Active", dto.Status);
        Assert.Null(repo.Stored);
    }

    [Fact]
    public async Task Given_OpenHandover_When_ConfirmAsync_Then_ThrowsConflictAndDoesNotWrite()
    {
        var repo = new FakeProofOfLifeRepository();
        var audit = new RecordingAuditService();
        var sut = new ProofOfLifeService(repo, new FakeOwnerHandoverRepository { HasOpen = true }, audit,
            new InlineTransactionManager(), new FakeCurrentUser(10), new FixedClock(new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc)));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.ConfirmAsync());
        Assert.Equal("HANDOVER_IN_PROGRESS", ex.Code);
        Assert.Null(repo.Stored);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Given_WarningProofOfLifeRow_When_ConfirmAsync_Then_ResetsStatusAndMissedCount()
    {
        var t0 = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var repo = new FakeProofOfLifeRepository
        {
            Stored = new ProofOfLife
            {
                UserId = 10,
                FrequencyDays = 45,
                GracePeriodDays = 14,
                LastPingAt = t0,
                NextPingDue = t0.AddDays(45),
                Status = ProofOfLifeStatus.Warning,
                MissedCount = 2,
            }
        };
        var audit = new RecordingAuditService();
        var sut = new ProofOfLifeService(repo, new FakeOwnerHandoverRepository(), audit,
            new InlineTransactionManager(), new FakeCurrentUser(10), new FixedClock(now));

        var dto = await sut.ConfirmAsync();

        Assert.Equal(45, dto.IntervalDays);
        Assert.Equal(14, dto.GraceDays);
        Assert.Equal(now, dto.LastConfirmedAt);
        Assert.Equal(now.AddDays(45), dto.NextDueAt);
        Assert.Equal("Active", dto.Status);
        Assert.Equal(0, repo.Stored.MissedCount);
        Assert.Single(audit.Entries, e => e.Action == AuditActions.ProofOfLifeConfirmed && e.EntityId == 10);
    }

    [Theory]
    [InlineData(29, 7, false)]
    [InlineData(30, 7, true)]
    [InlineData(365, 90, true)]
    [InlineData(366, 90, false)]
    [InlineData(90, 6, false)]
    [InlineData(90, 91, false)]
    public async Task Given_SettingsBoundaries_When_UpdateSettingsAsync_Then_Validated(int interval, int grace, bool ok)
    {
        var now = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var repo = new FakeProofOfLifeRepository();
        var audit = new RecordingAuditService();
        var sut = new ProofOfLifeService(repo, new FakeOwnerHandoverRepository(), audit,
            new InlineTransactionManager(), new FakeCurrentUser(10), new FixedClock(now));

        if (ok)
        {
            var dto = await sut.UpdateSettingsAsync(new UpdateProofOfLifeSettingsRequest(interval, grace));
            Assert.Equal(interval, dto.IntervalDays);
            Assert.Equal(grace, dto.GraceDays);
            Assert.Equal(now, dto.LastConfirmedAt);
            Assert.Equal(now.AddDays(interval), dto.NextDueAt);
            Assert.Equal([AuditActions.ProofOfLifeConfirmed, AuditActions.ProofOfLifeSettingsUpdated],
                audit.Entries.Select(e => e.Action));
        }
        else
        {
            await Assert.ThrowsAsync<ValidationException>(() =>
                sut.UpdateSettingsAsync(new UpdateProofOfLifeSettingsRequest(interval, grace)));
            Assert.Null(repo.Stored);
        }
    }

    [Fact]
    public async Task Given_ExistingRow_When_UpdateSettingsAsync_Then_RecalculatesNextDueFromLastPing()
    {
        var lastPing = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var repo = new FakeProofOfLifeRepository
        {
            Stored = new ProofOfLife
            {
                UserId = 10,
                FrequencyDays = 90,
                GracePeriodDays = 30,
                LastPingAt = lastPing,
                NextPingDue = lastPing.AddDays(90),
                Status = ProofOfLifeStatus.Active,
            }
        };
        var audit = new RecordingAuditService();
        var sut = new ProofOfLifeService(repo, new FakeOwnerHandoverRepository(), audit,
            new InlineTransactionManager(), new FakeCurrentUser(10), new FixedClock(now));

        var dto = await sut.UpdateSettingsAsync(new UpdateProofOfLifeSettingsRequest(60, 15));

        Assert.Equal(lastPing, dto.LastConfirmedAt);
        Assert.Equal(lastPing.AddDays(60), dto.NextDueAt);
        Assert.Equal([AuditActions.ProofOfLifeSettingsUpdated], audit.Entries.Select(e => e.Action));
    }

    [Fact]
    public async Task Given_ActivityService_When_InvalidPagingOrFromAfterTo_Then_ValidationException_AndUnspecifiedDatesBecomeUtc()
    {
        var auditRepo = new FakeAuditLogRepository();
        var vaultRepo = new FakeVaultRepository
        {
            Owned = new VaultListItem(5, "V", null, VaultStatus.Active, DateTime.UtcNow, DateTime.UtcNow, Guid.NewGuid(), 0)
        };
        var sut = new ActivityService(auditRepo, vaultRepo, new FakeCurrentUser(10));

        await Assert.ThrowsAsync<ValidationException>(() => sut.GetMyActivityAsync(0, 20));
        await Assert.ThrowsAsync<ValidationException>(() => sut.GetMyActivityAsync(1, 101));

        var from = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
        await Assert.ThrowsAsync<ValidationException>(() => sut.GetVaultAccessLogAsync(5, from, to, 1, 20));

        var unspecifiedFrom = new DateTime(2026, 12, 3, 1, 0, 0, DateTimeKind.Unspecified);
        var unspecifiedTo = new DateTime(2026, 12, 3, 2, 0, 0, DateTimeKind.Unspecified);
        await sut.GetVaultAccessLogAsync(5, unspecifiedFrom, unspecifiedTo, 1, 20);
        Assert.Equal(DateTimeKind.Utc, auditRepo.LastFrom!.Value.Kind);
        Assert.Equal(DateTimeKind.Utc, auditRepo.LastTo!.Value.Kind);
    }

    [Fact]
    public async Task Given_OwnerHandoverService_When_GetVaultExecutor_Then_SplitsOpenCurrentFromHistory()
    {
        var now = new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc);
        var handovers = new FakeOwnerHandoverRepository
        {
            Assignments =
            [
                new ExecutorAssignmentRow(2, 20, "Current Exec", ExecutorAssignmentMethod.OwnerNominated, ExecutorAssignmentStatus.Active, now, now, null),
                new ExecutorAssignmentRow(1, 19, "Old Exec", ExecutorAssignmentMethod.SystemRandom, ExecutorAssignmentStatus.Declined, now.AddDays(-5), now.AddDays(-4), now.AddDays(-4)),
            ]
        };
        var vaults = new FakeVaultRepository
        {
            Owned = new VaultListItem(5, "V", null, VaultStatus.Active, now, now, Guid.NewGuid(), 0)
        };
        var sut = new OwnerHandoverService(handovers, vaults, new FakeCurrentUser(10));

        var dto = await sut.GetVaultExecutorAsync(5);

        Assert.NotNull(dto.Current);
        Assert.Equal(2, dto.Current!.Id);
        var old = Assert.Single(dto.History);
        Assert.Equal(1, old.Id);
    }
}
