using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class ProofOfLifeMonitorServiceTests
{
    private static (
        ProofOfLifeMonitorService Sut,
        FakeProofOfLifeRepository PolRepo,
        FakeVaultRepository Vaults,
        FakeHandoverRequestRepository Handovers,
        FakeExecutorAssignmentRepository Assignments,
        FakeUserRepository Users,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeEmailDispatcher Emails,
        FakeClock Clock)
        CreateSut(params int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var polRepo = new FakeProofOfLifeRepository();
        var vaults = new FakeVaultRepository();
        var handovers = new FakeHandoverRequestRepository();
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var users = new FakeUserRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var random = new FakeRandomProvider(randomValues);

        var selection = new ExecutorSelectionService(
            assignments,
            vaults,
            notifRepo,
            notifications,
            audit,
            random,
            tx,
            emails,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        var sut = new ProofOfLifeMonitorService(
            polRepo,
            vaults,
            handovers,
            assignments,
            new FakeInvitationRepository(),
            users,
            selection,
            notifications,
            audit,
            tx,
            emails,
            random,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover),
            Options.Create(HandoverTestOptions.DefaultPol));

        return (sut, polRepo, vaults, handovers, assignments, users, notifRepo, audit, emails, clock);
    }

    [Fact]
    public async Task ProcessDueAsync_SendsReminderWithinWindow_AndRespectsCooldown()
    {
        var (sut, polRepo, _, _, _, _, notifRepo, audit, emails, clock) = CreateSut();
        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var pol = new ProofOfLife
        {
            CheckId = 1,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-85),
            NextPingDue = clock.UtcNow.AddDays(5), // within 7-day reminder window
            Status = ProofOfLifeStatus.Active,
            User = owner,
        };
        polRepo.Items.Add(pol);

        var first = await sut.ProcessDueAsync();
        Assert.Equal(1, first);
        Assert.Equal(clock.UtcNow, pol.LastReminderSentAt);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ProofOfLifeReminderSent);
        Assert.Single(notifRepo.Items);
        Assert.Single(emails.Enqueued);

        // Within 24h cooldown -> skipped
        clock.UtcNow = clock.UtcNow.AddHours(12);
        var second = await sut.ProcessDueAsync();
        Assert.Equal(0, second);
    }

    [Fact]
    public async Task ProcessDueAsync_PastNextPingDue_TransitionsToWarning()
    {
        var (sut, polRepo, _, _, _, _, _, audit, emails, clock) = CreateSut();
        var pol = new ProofOfLife
        {
            CheckId = 2,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-95),
            NextPingDue = clock.UtcNow.AddDays(-5), // overdue, still in 30-day grace
            Status = ProofOfLifeStatus.Active,
            User = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active },
        };
        polRepo.Items.Add(pol);

        var processed = await sut.ProcessDueAsync();

        Assert.Equal(1, processed);
        Assert.Equal(ProofOfLifeStatus.Warning, pol.Status);
        Assert.Equal(1, pol.MissedCount);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ProofOfLifeWarning);
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task ProcessDueAsync_PastGracePeriod_TriggersAndOpensDeadManSwitchHandover()
    {
        var (sut, polRepo, vaults, handovers, assignments, _, notifRepo, audit, emails, clock) = CreateSut(0xABCDEF);
        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var exec = new User { UserId = 20, FullName = "Exec", Email = "exec@test.dev", Status = UserStatus.Active };
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault 1", Status = VaultStatus.Active, Owner = owner };
        vaults.Vaults.Add(vault);

        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-100),
            Executor = exec,
            Vault = vault,
        });
        assignments.Candidates.Add(new DAL.Repositories.Interfaces.ExecutorCandidateSnapshot(
            20, "Exec", "exec@test.dev", UserStatus.Active, null, true, false, false, 1, false, true));

        var pol = new ProofOfLife
        {
            CheckId = 3,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-130),
            NextPingDue = clock.UtcNow.AddDays(-40),
            Status = ProofOfLifeStatus.Warning,
            MissedCount = 1,
            User = owner,
        };
        polRepo.Items.Add(pol);

        var processed = await sut.ProcessDueAsync();

        Assert.Equal(1, processed);
        Assert.Equal(ProofOfLifeStatus.Triggered, pol.Status);
        Assert.Equal(VaultStatus.UnderHandover, vault.Status);

        var req = Assert.Single(handovers.Requests);
        Assert.Equal(HandoverRequestType.DeadManSwitch, req.RequestType);
        Assert.Equal(HandoverRequestStatus.Pending_Executor, req.Status);
        Assert.Equal(20, req.ExecutorId);
        Assert.StartsWith($"HC-{clock.UtcNow:yyyy}-", req.CaseNumber);
        Assert.Equal(clock.UtcNow.AddDays(7), req.ExecutorAcceptDeadline);

        var history = Assert.Single(handovers.Histories);
        Assert.Equal(HandoverRequestStatus.Pending_Executor, history.ToStatus);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ProofOfLifeTriggered);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverOpened);
        Assert.Contains(notifRepo.Items, n => n.UserId == 10 && n.Type == "HandoverOpened");
        Assert.Contains(notifRepo.Items, n => n.UserId == 20 && n.Type == "HandoverOpened");
        Assert.Equal(2, emails.Enqueued.Count); // owner + executor
    }

    [Fact]
    public async Task ProcessDueAsync_ActivePastGracePeriod_SkipsVaultWithExistingOpenHandover()
    {
        var (sut, polRepo, vaults, handovers, assignments, _, _, audit, _, clock) = CreateSut();
        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault 1", Status = VaultStatus.Active, Owner = owner };
        vaults.Vaults.Add(vault);

        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-100),
            Vault = vault,
        });

        handovers.Requests.Add(new HandoverRequest
        {
            RequestId = 99,
            VaultId = 1,
            ExecutorId = 20,
            CaseNumber = "HC-2026-EXISTING",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
            InitiatedAt = clock.UtcNow.AddDays(-1),
            Vault = vault,
        });

        var pol = new ProofOfLife
        {
            CheckId = 4,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-130),
            NextPingDue = clock.UtcNow.AddDays(-35),
            Status = ProofOfLifeStatus.Active,
            User = owner,
        };
        polRepo.Items.Add(pol);

        var processed = await sut.ProcessDueAsync();

        Assert.Equal(1, processed);
        Assert.Equal(ProofOfLifeStatus.Triggered, pol.Status);
        Assert.Single(handovers.Requests); // no duplicate handover created
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ProofOfLifeTriggered);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.HandoverOpened);
    }

    [Fact]
    public async Task ProcessDueAsync_PendingAssignmentReplaced_SetsWasPendingReasonAndAvoidsDuplicateExecutorEmail()
    {
        var (sut, polRepo, vaults, handovers, assignments, _, notifRepo, audit, emails, clock) = CreateSut(0, 0x123456);
        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault 1", Status = VaultStatus.Active, Owner = owner };
        vaults.Vaults.Add(vault);

        var pendingAssignment = new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-10),
            Vault = vault,
        };
        assignments.Assignments.Add(pendingAssignment);
        assignments.Candidates.Add(new DAL.Repositories.Interfaces.ExecutorCandidateSnapshot(
            21, "Exec 21", "exec21@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        polRepo.Items.Add(new ProofOfLife
        {
            CheckId = 5,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-130),
            NextPingDue = clock.UtcNow.AddDays(-40),
            Status = ProofOfLifeStatus.Warning,
            MissedCount = 1,
            User = owner,
        });

        var processed = await sut.ProcessDueAsync();

        Assert.Equal(1, processed);
        Assert.Equal(ExecutorAssignmentStatus.Replaced, pendingAssignment.Status);
        Assert.Equal("Replaced when proof-of-life triggered.", pendingAssignment.EndReason);
        Assert.Single(handovers.Requests);
        Assert.Equal(21, handovers.Requests[0].ExecutorId);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Single(emails.Enqueued, e => e.ToAddress == "exec21@test.dev");
        Assert.Contains(notifRepo.Items, n => n.UserId == 21 && n.Type == "HandoverOpened");
    }
}
