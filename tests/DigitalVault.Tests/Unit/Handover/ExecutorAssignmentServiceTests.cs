using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class ExecutorAssignmentServiceTests
{
    private static (
        ExecutorAssignmentService Sut,
        FakeExecutorAssignmentRepository Assignments,
        FakeVaultRepository Vaults,
        FakeHandoverRequestRepository Handovers,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock)
        CreateSut(int currentUserId = 10, params int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = currentUserId };
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var vaults = new FakeVaultRepository();
        var handovers = new FakeHandoverRequestRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        vaults.Vaults.Add(new Vault
        {
            VaultId = 1,
            OwnerId = 10,
            VaultName = "Primary Vault",
            Status = VaultStatus.Active,
            Owner = new User { UserId = 10, FullName = "Owner One", Email = "owner@test.dev", Status = UserStatus.Active },
        });

        var selection = new ExecutorSelectionService(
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

        var sut = new ExecutorAssignmentService(
            assignments,
            vaults,
            handovers,
            selection,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        return (sut, assignments, vaults, handovers, notifRepo, audit, tx, emails, currentUser, clock);
    }

    [Fact]
    public async Task NominateAsync_ReplacesOpenAssignment_FlushingBeforeInsert()
    {
        var (sut, assignments, _, _, _, audit, tx, emails, _, clock) = CreateSut(currentUserId: 10);
        var old = new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedByUserId = 10,
            AssignedAt = clock.UtcNow.AddDays(-5),
        };
        assignments.Assignments.Add(old);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, "Exec Two", "exec2@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var saveBeforeAdd = tx.SaveChangesCallCount;
        var dto = await sut.NominateAsync(1, new NominateExecutorRequest(21));

        Assert.Equal(ExecutorAssignmentStatus.Revoked, old.Status);
        Assert.True(assignments.SaveChangesAtLastAdd > saveBeforeAdd);
        Assert.Equal(21, dto.ExecutorId);
        Assert.Equal("Pending", dto.Status);
        Assert.Equal("OwnerNominated", dto.AssignmentMethod);
        Assert.Null(dto.CandidatePoolSize);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorNominated);
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task NominateAsync_ForAnotherOwnersVault_ThrowsNotFound404()
    {
        var (sut, _, _, _, _, _, _, _, _, _) = CreateSut(currentUserId: 999);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.NominateAsync(1, new NominateExecutorRequest(21)));
    }

    [Fact]
    public async Task AcceptAssignmentAsync_AtMaxActiveCasesBoundary_SucceedsAndTransitionsToActive()
    {
        var (sut, assignments, vaults, _, notifRepo, audit, _, emails, _, clock) = CreateSut(currentUserId: 20);
        var assignment = new ExecutorAssignment
        {
            ExecutorAssignmentId = 7,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-1),
            AcceptDeadline = clock.UtcNow.AddDays(6),
            Vault = vaults.Vaults[0],
            Executor = new User { UserId = 20, FullName = "Exec 20", Email = "e20@test.dev", Status = UserStatus.Active },
        };
        assignments.Assignments.Add(assignment);
        // OpenAssignmentCount = 10 includes this Pending slot (HasOpenAssignmentOnVault = true).
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            20, "Exec 20", "e20@test.dev", UserStatus.Active, null, true, false, false, 10, false, true));

        var dto = await sut.AcceptAssignmentAsync(7);

        Assert.Equal("Active", dto.Status);
        Assert.Equal(clock.UtcNow, dto.RespondedAt);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorAccepted);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "ExecutorAccepted");
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task AcceptAssignmentAsync_WrongExecutor_ThrowsNotFound404()
    {
        var (sut, assignments, vaults, _, _, _, _, _, _, clock) = CreateSut(currentUserId: 99);
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 7,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow,
            AcceptDeadline = clock.UtcNow.AddDays(7),
            Vault = vaults.Vaults[0],
        });

        await Assert.ThrowsAsync<NotFoundException>(() => sut.AcceptAssignmentAsync(7));
    }

    [Fact]
    public async Task DeclineAssignmentAsync_OnDraftVault_TransitionsToDeclinedAndNotifiesOwner()
    {
        var (sut, assignments, vaults, _, notifRepo, audit, _, emails, _, clock) = CreateSut(currentUserId: 20);
        vaults.Vaults[0].Status = VaultStatus.Draft;
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 8,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-1),
            AcceptDeadline = clock.UtcNow.AddDays(6),
            Vault = vaults.Vaults[0],
            Executor = new User { UserId = 20, FullName = "Exec 20", Email = "e20@test.dev", Status = UserStatus.Active },
        });

        var dto = await sut.DeclineAssignmentAsync(8, new DeclineAssignmentRequest("Too busy"));

        Assert.Equal("Declined", dto.Status);
        Assert.Equal("Too busy", dto.EndReason);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorDeclined);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "ExecutorDeclined");
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task DeclineAssignmentAsync_OnActiveVault_RandomlyAssignsReplacementOrNotifiesAdminWhenEmpty()
    {
        var (sut, assignments, vaults, _, notifRepo, audit, tx, emails, _, clock) = CreateSut(currentUserId: 20, randomValues: 0);
        var declined = new ExecutorAssignment
        {
            ExecutorAssignmentId = 8,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-1),
            AcceptDeadline = clock.UtcNow.AddDays(6),
            Vault = vaults.Vaults[0],
            Executor = new User { UserId = 20, FullName = "Exec 20", Email = "e20@test.dev", Status = UserStatus.Active },
        };
        assignments.Assignments.Add(declined);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            24, "Exec 24", "e24@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var saveBefore = tx.SaveChangesCallCount;
        var dto = await sut.DeclineAssignmentAsync(8, new DeclineAssignmentRequest("Too busy"));

        Assert.Equal("Declined", dto.Status);
        Assert.True(assignments.SaveChangesAtLastAdd > saveBefore);
        Assert.Contains(assignments.Assignments, a => a.ExecutorId == 24 && a.Status == ExecutorAssignmentStatus.Pending);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorDeclined);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Equal(3, emails.Enqueued.Count); // owner declined + new executor + owner assigned

        // When no candidate is available, owner & admin are notified and failure is audited
        var (sutEmpty, assignmentsEmpty, vaultsEmpty, _, notifEmpty, auditEmpty, _, emailsEmpty, _, clockEmpty) = CreateSut(currentUserId: 20);
        assignmentsEmpty.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 9,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clockEmpty.UtcNow.AddDays(-1),
            AcceptDeadline = clockEmpty.UtcNow.AddDays(6),
            Vault = vaultsEmpty.Vaults[0],
            Executor = new User { UserId = 20, FullName = "Exec 20", Email = "e20@test.dev", Status = UserStatus.Active },
        });

        await sutEmpty.DeclineAssignmentAsync(9, new DeclineAssignmentRequest("Unavailable"));
        Assert.Contains(auditEmpty.Entries, e => e.Action == AuditActions.ExecutorRandomAssignmentFailed && e.Result == AuditResults.Failure);
        Assert.Contains(notifEmpty.Items, n => n.UserId == 10 && n.Type == "ExecutorAssignmentFailed");
        Assert.Contains(notifEmpty.Items, n => n.UserId == 900 && n.Type == "ExecutorAssignmentFailed");
        Assert.Equal(2, emailsEmpty.Enqueued.Count);
    }

    [Fact]
    public async Task RevokeAsync_OnActiveVault_RevokesAndRandomlyAssignsReplacement()
    {
        var (sut, assignments, vaults, _, _, audit, _, emails, _, clock) = CreateSut(currentUserId: 10, randomValues: 0);
        var current = new ExecutorAssignment
        {
            ExecutorAssignmentId = 9,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-2),
            Vault = vaults.Vaults[0],
            Executor = new User { UserId = 20, FullName = "Exec 20", Email = "e20@test.dev", Status = UserStatus.Active },
        };
        assignments.Assignments.Add(current);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            22, "Exec 22", "e22@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var result = await sut.RevokeAsync(1);

        Assert.Equal(ExecutorAssignmentStatus.Revoked, current.Status);
        Assert.NotNull(result.Current);
        Assert.Equal(22, result.Current!.ExecutorId);
        Assert.Equal("SystemRandom", result.Current.AssignmentMethod);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRevoked);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Equal(3, emails.Enqueued.Count); // revoked exec + new exec + owner
    }

    [Fact]
    public async Task ProcessExpiredAssignmentsAsync_ExpiresOverdueAndRandomsReplacementOnActiveVault()
    {
        var (sut, assignments, vaults, _, _, audit, _, emails, _, clock) = CreateSut(currentUserId: 10, randomValues: 0);
        var expired = new ExecutorAssignment
        {
            ExecutorAssignmentId = 11,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-8),
            AcceptDeadline = clock.UtcNow.AddDays(-1),
            Vault = vaults.Vaults[0],
        };
        assignments.Assignments.Add(expired);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            23, "Exec 23", "e23@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var count = await sut.ProcessExpiredAssignmentsAsync();

        Assert.Equal(1, count);
        Assert.Equal(ExecutorAssignmentStatus.Declined, expired.Status);
        Assert.Equal("Accept SLA expired", expired.EndReason);
        Assert.Contains(assignments.Assignments, a => a.ExecutorId == 23 && a.Status == ExecutorAssignmentStatus.Pending);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorTimedOut);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Equal(3, emails.Enqueued.Count);
    }

    [Fact]
    public async Task AcceptAssignmentAsync_ExpiredOrNonPending_ThrowsConflict409()
    {
        var (sut, assignments, vaults, _, _, _, _, _, _, clock) = CreateSut(currentUserId: 20);
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 20,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-8),
            AcceptDeadline = clock.UtcNow.AddMinutes(-1),
            Vault = vaults.Vaults[0],
        });

        var expiredEx = await Assert.ThrowsAsync<ConflictException>(() => sut.AcceptAssignmentAsync(20));
        Assert.Equal("EXECUTOR_ACCEPT_EXPIRED", expiredEx.Code);

        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 21,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-2),
            Vault = vaults.Vaults[0],
        });

        var stateEx = await Assert.ThrowsAsync<ConflictException>(() => sut.AcceptAssignmentAsync(21));
        Assert.Equal("EXECUTOR_INVALID_STATE", stateEx.Code);
    }

    [Fact]
    public async Task NominateAndRevoke_WhenVaultUnderHandoverOrDraft_EnforcesStateRules()
    {
        var (sut, assignments, vaults, handovers, _, _, _, _, _, clock) = CreateSut(currentUserId: 10);

        // Draft vault: Revoke does not assign random replacement
        vaults.Vaults[0].Status = VaultStatus.Draft;
        var draftAssign = new ExecutorAssignment
        {
            ExecutorAssignmentId = 30,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow,
            Vault = vaults.Vaults[0],
        };
        assignments.Assignments.Add(draftAssign);

        var revoked = await sut.RevokeAsync(1);
        Assert.Equal(ExecutorAssignmentStatus.Revoked, draftAssign.Status);
        Assert.Null(revoked.Current);

        // UnderHandover vault: Nominate rejected 409
        vaults.Vaults[0].Status = VaultStatus.UnderHandover;
        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.NominateAsync(1, new NominateExecutorRequest(21)));
        Assert.Equal("VAULT_INVALID_STATE", ex.Code);

        // Active vault with open handover request: Nominate rejected 409
        vaults.Vaults[0].Status = VaultStatus.Active;
        handovers.Requests.Add(new HandoverRequest
        {
            RequestId = 99,
            VaultId = 1,
            CaseNumber = "HC-2026-000099",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
            InitiatedAt = clock.UtcNow,
        });
        var openCaseEx = await Assert.ThrowsAsync<ConflictException>(() => sut.NominateAsync(1, new NominateExecutorRequest(21)));
        Assert.Equal("VAULT_INVALID_STATE", openCaseEx.Code);
    }

    [Fact]
    public async Task ClosedVault_BlocksNominateRevokeAcceptAndDecline_WithVaultClosed()
    {
        var (sut, assignments, vaults, _, _, _, _, _, _, clock) = CreateSut(currentUserId: 10);
        vaults.Vaults[0].Status = VaultStatus.Closed;
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, "Exec Two", "exec2@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var nomEx = await Assert.ThrowsAsync<ConflictException>(() => sut.NominateAsync(1, new NominateExecutorRequest(21)));
        Assert.Equal("VAULT_CLOSED", nomEx.Code);

        var revEx = await Assert.ThrowsAsync<ConflictException>(() => sut.RevokeAsync(1));
        Assert.Equal("VAULT_CLOSED", revEx.Code);

        var (execSut, execAssignments, execVaults, _, _, _, _, _, _, execClock) = CreateSut(currentUserId: 20);
        execVaults.Vaults[0].Status = VaultStatus.Closed;
        execAssignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 50,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = execClock.UtcNow.AddDays(-1),
            AcceptDeadline = execClock.UtcNow.AddDays(6),
            Vault = execVaults.Vaults[0],
        });

        var accEx = await Assert.ThrowsAsync<ConflictException>(() => execSut.AcceptAssignmentAsync(50));
        Assert.Equal("VAULT_CLOSED", accEx.Code);

        var decEx = await Assert.ThrowsAsync<ConflictException>(() => execSut.DeclineAssignmentAsync(50, new DeclineAssignmentRequest("Closed")));
        Assert.Equal("VAULT_CLOSED", decEx.Code);
    }

    [Fact]
    public async Task GetEligibleExecutorsAsync_FiltersByOwnershipEligibilitySearchAndPaging()
    {
        var (sut, assignments, _, _, _, _, _, _, _, clock) = CreateSut(currentUserId: 10);
        assignments.Candidates.AddRange(
        [
            new ExecutorCandidateSnapshot(10, "Owner Self", "owner@test.dev", UserStatus.Active, null, true, true, false, 0, false, false),
            new ExecutorCandidateSnapshot(21, "Alice Tran", "alice@test.dev", UserStatus.Active, null, true, false, false, 1, false, false),
            new ExecutorCandidateSnapshot(22, "Bob Nguyen", "bob@test.dev", UserStatus.Active, null, true, false, true, 0, false, false),
            new ExecutorCandidateSnapshot(23, "Alice Le", "alice2@test.dev", UserStatus.Active, null, true, false, false, 0, false, false),
            new ExecutorCandidateSnapshot(24, "Locked Exec", "locked@test.dev", UserStatus.Active, clock.UtcNow.AddHours(1), true, false, false, 0, false, false),
            new ExecutorCandidateSnapshot(25, "Ended Exec", "ended@test.dev", UserStatus.Active, null, true, false, false, 0, true, false),
        ]);

        var page1 = await sut.GetEligibleExecutorsAsync(vaultId: 1, search: "alice", page: 1, pageSize: 1);
        Assert.Equal(2, page1.TotalCount);
        Assert.Single(page1.Items);
        Assert.Equal(23, page1.Items[0].UserId);
        Assert.Equal("Alice Le", page1.Items[0].FullName);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.GetEligibleExecutorsAsync(vaultId: 999, search: null, page: 1, pageSize: 20));
    }
}
