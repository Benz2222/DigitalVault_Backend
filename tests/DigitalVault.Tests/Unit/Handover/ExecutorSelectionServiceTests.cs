using System.Data;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class ExecutorSelectionServiceTests
{
    private static (
        ExecutorSelectionService Sut,
        FakeExecutorAssignmentRepository Assignments,
        FakeVaultRepository Vaults,
        FakeNotificationRepository Notifications,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeClock Clock)
        CreateSut(params int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var vaults = new FakeVaultRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        vaults.Vaults.Add(new Vault
        {
            VaultId = 1,
            OwnerId = 10,
            VaultName = "Family Vault",
            Status = VaultStatus.Active,
            Owner = new User { UserId = 10, FullName = "Owner One", Email = "owner@test.dev", Status = UserStatus.Active },
        });

        var sut = new ExecutorSelectionService(
            assignments,
            vaults,
            notifRepo,
            notifications,
            audit,
            new FakeRandomProvider(randomValues),
            tx,
            emails,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        return (sut, assignments, vaults, notifRepo, audit, tx, emails, clock);
    }

    [Fact]
    public async Task AssignRandomAsync_SelectsDeterministicCandidate_WithPoolSizeAndSlaDeadline()
    {
        var (sut, assignments, _, notifRepo, audit, tx, emails, clock) = CreateSut(1);
        assignments.Candidates.AddRange(
        [
            new ExecutorCandidateSnapshot(20, "Exec A", "a@exec.dev", UserStatus.Active, null, true, false, false, 1, false, false),
            new ExecutorCandidateSnapshot(21, "Exec B", "b@exec.dev", UserStatus.Active, null, true, false, false, 0, false, false),
            new ExecutorCandidateSnapshot(22, "Exec C", "c@exec.dev", UserStatus.Active, null, true, false, false, 2, false, false),
        ]);

        var result = await sut.AssignRandomAsync(1, "VaultActivated", 10);

        Assert.Equal(21, result.ExecutorId);
        Assert.Equal(ExecutorAssignmentStatus.Pending, result.Status);
        Assert.Equal(ExecutorAssignmentMethod.SystemRandom, result.AssignmentMethod);
        Assert.Equal(3, result.CandidatePoolSize);
        Assert.Null(result.AssignedByUserId);
        Assert.Equal(clock.UtcNow, result.AssignedAt);
        Assert.Equal(clock.UtcNow.AddDays(7), result.AcceptDeadline);
        Assert.Contains(IsolationLevel.Serializable, tx.IsolationLevels);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned && e.Result == AuditResults.Success);
        Assert.Contains(notifRepo.Items, n => n.UserId == 21 && n.Type == "ExecutorRandomAssigned");
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "ExecutorRandomAssigned");
        Assert.Equal(2, emails.Enqueued.Count);
    }

    [Fact]
    public async Task AssignRandomAsync_WhenPoolEmpty_ThrowsNoEligibleExecutor422()
    {
        var (sut, _, _, _, _, _, emails, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.AssignRandomAsync(1, "VaultActivated", 10));

        Assert.Equal("NO_ELIGIBLE_EXECUTOR", ex.Code);
        Assert.Empty(emails.Enqueued);
    }

    [Fact]
    public async Task TryAssignRandomAsync_WhenPoolEmpty_ReturnsNullAndNotifiesOwnerAndAdmin()
    {
        var (sut, _, _, notifRepo, audit, _, emails, _) = CreateSut();

        var result = await sut.TryAssignRandomAsync(1, "ExecutorAcceptSlaExpired", null);

        Assert.Null(result);
        Assert.Contains(audit.Entries, e =>
            e.Action == AuditActions.ExecutorRandomAssignmentFailed && e.Result == AuditResults.Failure);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "ExecutorAssignmentFailed");
        Assert.Contains(notifRepo.Items, n => n.UserId == 900 && n.Type == "ExecutorAssignmentFailed");
        Assert.Single(emails.Enqueued);
    }
}
