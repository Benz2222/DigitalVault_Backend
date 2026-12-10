using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class BeneficiaryReceiptServiceTests
{
    private static (
        BeneficiaryReceiptService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeExecutorAssignmentRepository Assignments,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeEmailDispatcher Emails,
        FakeCurrentUser CurrentUser,
        FakeClock Clock)
        CreateSut(int currentUserId = 30)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = currentUserId };
        var handovers = new FakeHandoverRequestRepository();
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new BeneficiaryReceiptService(
            handovers,
            assignments,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock);

        return (sut, handovers, assignments, notifRepo, audit, emails, currentUser, clock);
    }

    private static (Vault Vault, HandoverRequest Request, ExecutorAssignment ExecAssignment, HandoverCase Case1, HandoverCase Case2)
        BuildReleasedScenario(DateTime now)
    {
        var exec = new User { UserId = 20, FullName = "Exec", Email = "exec@test.dev", Status = UserStatus.Active };
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault", Status = VaultStatus.Released };
        var execAssign = new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = now.AddDays(-20),
            Executor = exec,
            Vault = vault,
        };
        var req = new HandoverRequest
        {
            RequestId = 50,
            VaultId = 1,
            ExecutorId = 20,
            CaseNumber = "HC-2026-000050",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.In_Progress,
            InitiatedAt = now.AddDays(-5),
            ReleasedAt = now.AddDays(-1),
            Vault = vault,
            Executor = exec,
        };

        var asset1 = new DigitalAsset { AssetId = 100, VaultId = 1, AssetName = "Wallet A", AssetType = "Crypto", Status = AssetStatus.Active };
        var asset2 = new DigitalAsset { AssetId = 101, VaultId = 1, AssetName = "Account B", AssetType = "Account", Status = AssetStatus.Active };

        var case1 = new HandoverCase
        {
            HandoverId = 1,
            RequestId = 50,
            AssignmentId = 10,
            Status = HandoverCaseStatus.In_Progress,
            GrantedAt = now.AddDays(-1),
            Request = req,
            Assignment = new BeneficiaryAssignment { AssignmentId = 10, AssetId = 100, BeneficiaryId = 30, Allocation = 100m, Status = BeneficiaryAssignmentStatus.Active, Asset = asset1 },
        };
        var case2 = new HandoverCase
        {
            HandoverId = 2,
            RequestId = 50,
            AssignmentId = 11,
            Status = HandoverCaseStatus.In_Progress,
            GrantedAt = now.AddDays(-1),
            Request = req,
            Assignment = new BeneficiaryAssignment { AssignmentId = 11, AssetId = 101, BeneficiaryId = 31, Allocation = 100m, Status = BeneficiaryAssignmentStatus.Active, Asset = asset2 },
        };

        return (vault, req, execAssign, case1, case2);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WhenOtherGrantsRemain_DoesNotAutoCompleteRequest()
    {
        var (sut, handovers, assignments, _, audit, emails, _, clock) = CreateSut(currentUserId: 30);
        var (vault, req, execAssign, case1, case2) = BuildReleasedScenario(clock.UtcNow);
        assignments.Assignments.Add(execAssign);
        handovers.Requests.Add(req);
        handovers.Cases.AddRange([case1, case2]);

        var dto = await sut.ConfirmReceiptAsync(1, new ConfirmReceiptRequest("Received safely"));

        Assert.Equal("Received", dto.GrantStatus);
        Assert.Equal("In_Progress", dto.RequestStatus);
        Assert.False(dto.RequestAutoCompleted);
        Assert.Equal(VaultStatus.Released, vault.Status);
        Assert.Single(handovers.Receipts);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.BeneficiaryReceiptConfirmed);
        Assert.Empty(emails.Enqueued);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_LastGrant_DoesNotCloseVault_ButNotifiesExecutor()
    {
        var (sut, handovers, assignments, notifRepo, audit, emails, _, clock) = CreateSut(currentUserId: 31);
        var (vault, req, execAssign, case1, case2) = BuildReleasedScenario(clock.UtcNow);
        case1.Status = HandoverCaseStatus.Received;
        assignments.Assignments.Add(execAssign);
        handovers.Requests.Add(req);
        handovers.Cases.AddRange([case1, case2]);

        var dto = await sut.ConfirmReceiptAsync(2, new ConfirmReceiptRequest(null));

        Assert.Equal("Received", dto.GrantStatus);
        Assert.Equal("In_Progress", dto.RequestStatus);
        Assert.False(dto.RequestAutoCompleted);
        Assert.Equal(HandoverRequestStatus.In_Progress, req.Status);
        Assert.Null(req.CompletedAt);
        Assert.Equal(VaultStatus.Released, vault.Status);
        Assert.Equal(ExecutorAssignmentStatus.Active, execAssign.Status);
        Assert.Empty(handovers.Histories);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.BeneficiaryReceiptConfirmed);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.HandoverCompleted);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.VaultClosed);
        Assert.Contains(notifRepo.Items, n => n.UserId == 20 && n.Type == "AllReceiptsConfirmed");
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WrongBeneficiary_ThrowsNotFound404()
    {
        var (sut, handovers, _, _, _, _, _, clock) = CreateSut(currentUserId: 999);
        var (_, req, _, case1, _) = BuildReleasedScenario(clock.UtcNow);
        handovers.Requests.Add(req);
        handovers.Cases.Add(case1);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.ConfirmReceiptAsync(1, new ConfirmReceiptRequest(null)));
    }

    [Fact]
    public async Task ConfirmReceiptAsync_AlreadyReceived_ThrowsConflict409()
    {
        var (sut, handovers, _, _, _, _, _, clock) = CreateSut(currentUserId: 30);
        var (_, req, _, case1, _) = BuildReleasedScenario(clock.UtcNow);
        case1.Status = HandoverCaseStatus.Received;
        handovers.Requests.Add(req);
        handovers.Cases.Add(case1);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => sut.ConfirmReceiptAsync(1, new ConfirmReceiptRequest(null)));

        Assert.Equal("HANDOVER_INVALID_STATE", ex.Code);
    }

    [Theory]
    [InlineData(HandoverCaseStatus.Pending)]
    [InlineData(HandoverCaseStatus.Cancelled)]
    public async Task ConfirmReceiptAsync_PendingOrCancelledGrant_ThrowsNotFound404(HandoverCaseStatus status)
    {
        var (sut, handovers, _, _, _, _, _, clock) = CreateSut(currentUserId: 30);
        var (_, req, _, case1, _) = BuildReleasedScenario(clock.UtcNow);
        case1.Status = status;
        handovers.Requests.Add(req);
        handovers.Cases.Add(case1);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.ConfirmReceiptAsync(1, new ConfirmReceiptRequest(null)));
    }

    [Fact]
    public async Task ConfirmReceiptAsync_WhenRequestAlreadyCompletedByExecutor_ConfirmsWithoutAutoComplete()
    {
        var (sut, handovers, assignments, _, audit, emails, _, clock) = CreateSut(currentUserId: 30);
        var (vault, req, execAssign, case1, case2) = BuildReleasedScenario(clock.UtcNow);
        req.Status = HandoverRequestStatus.Completed;
        vault.Status = VaultStatus.Closed;
        execAssign.Status = ExecutorAssignmentStatus.Completed;
        case2.Status = HandoverCaseStatus.Received;
        assignments.Assignments.Add(execAssign);
        handovers.Requests.Add(req);
        handovers.Cases.AddRange([case1, case2]);

        var dto = await sut.ConfirmReceiptAsync(1, new ConfirmReceiptRequest("Late confirmation"));

        Assert.Equal("Received", dto.GrantStatus);
        Assert.Equal("Completed", dto.RequestStatus);
        Assert.False(dto.RequestAutoCompleted);
        Assert.Single(handovers.Receipts);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.BeneficiaryReceiptConfirmed);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.HandoverCompleted);
        Assert.Empty(emails.Enqueued);
    }
}
