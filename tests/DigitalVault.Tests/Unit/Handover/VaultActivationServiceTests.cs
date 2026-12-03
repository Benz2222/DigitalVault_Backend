using System.Data;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class VaultActivationServiceTests
{
    private static (
        VaultActivationService Sut,
        FakeVaultRepository Vaults,
        FakeExecutorAssignmentRepository Assignments,
        FakeProofOfLifeRepository PolRepo,
        FakeAuditService Audit,
        FakeTransactionManager Tx,
        FakeEmailDispatcher Emails,
        FakeClock Clock)
        CreateSut(int currentUserId = 10, params int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = currentUserId };
        var vaults = new FakeVaultRepository();
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var polRepo = new FakeProofOfLifeRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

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

        var sut = new VaultActivationService(
            vaults,
            assignments,
            polRepo,
            selection,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover),
            Options.Create(HandoverTestOptions.DefaultPol));

        return (sut, vaults, assignments, polRepo, audit, tx, emails, clock);
    }

    private static Vault BuildReadyDraftVault(
        int vaultId = 1,
        int ownerId = 10,
        decimal allocation1 = 60.00m,
        decimal allocation2 = 40.00m,
        UserStatus beneficiaryStatus = UserStatus.Active)
    {
        var owner = new User { UserId = ownerId, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var ben1 = new User { UserId = 30, FullName = "Ben1", Email = "b1@test.dev", Status = beneficiaryStatus };
        var ben2 = new User { UserId = 31, FullName = "Ben2", Email = "b2@test.dev", Status = UserStatus.Active };

        var asset = new DigitalAsset
        {
            AssetId = 100,
            VaultId = vaultId,
            AssetName = "Crypto Seed",
            AssetType = "Crypto",
            Status = AssetStatus.Active,
            BeneficiaryAssignments =
            [
                new BeneficiaryAssignment { AssignmentId = 1, AssetId = 100, BeneficiaryId = 30, Allocation = allocation1, Status = BeneficiaryAssignmentStatus.Active, Beneficiary = ben1 },
                new BeneficiaryAssignment { AssignmentId = 2, AssetId = 100, BeneficiaryId = 31, Allocation = allocation2, Status = BeneficiaryAssignmentStatus.Active, Beneficiary = ben2 },
            ],
        };

        return new Vault
        {
            VaultId = vaultId,
            OwnerId = ownerId,
            VaultName = "Draft Vault",
            Status = VaultStatus.Draft,
            Owner = owner,
            DigitalAssets = [asset],
        };
    }

    [Fact]
    public async Task ActivateAsync_ReadyVaultWithoutExecutor_RandomlyAssignsAndCreatesProofOfLife()
    {
        var (sut, vaults, assignments, polRepo, audit, tx, emails, clock) = CreateSut();
        var vault = BuildReadyDraftVault();
        vaults.Vaults.Add(vault);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            20, "Exec 20", "e20@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var result = await sut.ActivateAsync(1);

        Assert.Equal("Active", result.Status);
        Assert.Equal(VaultStatus.Active, vault.Status);
        Assert.Equal(20, result.AssignedExecutorId);
        Assert.Contains(IsolationLevel.Serializable, tx.IsolationLevels);
        var pol = Assert.Single(polRepo.Items);
        Assert.Equal(10, pol.UserId);
        Assert.Equal(ProofOfLifeStatus.Active, pol.Status);
        Assert.Equal(clock.UtcNow.AddDays(90), pol.NextPingDue);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.VaultActivated);
        Assert.Equal(2, emails.Enqueued.Count);
    }

    [Fact]
    public async Task ActivateAsync_WhenAllocationNot100_ThrowsBusinessRule422()
    {
        var (sut, vaults, _, _, _, _, _, _) = CreateSut();
        vaults.Vaults.Add(BuildReadyDraftVault(allocation1: 50.00m, allocation2: 40.00m));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.ActivateAsync(1));

        Assert.Equal("VAULT_INCOMPLETE_ALLOCATION", ex.Code);
    }

    [Fact]
    public async Task ActivateAsync_WhenBeneficiaryNotActive_ThrowsBusinessRule422()
    {
        var (sut, vaults, _, _, _, _, _, _) = CreateSut();
        vaults.Vaults.Add(BuildReadyDraftVault(beneficiaryStatus: UserStatus.PendingVerification));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.ActivateAsync(1));

        Assert.Equal("BENEFICIARY_NOT_ACTIVE", ex.Code);
    }

    [Fact]
    public async Task ActivateAsync_WhenNoEligibleExecutor_Throws422AndKeepsVaultDraft()
    {
        var (sut, vaults, _, polRepo, _, _, _, _) = CreateSut();
        var vault = BuildReadyDraftVault();
        vaults.Vaults.Add(vault);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.ActivateAsync(1));

        Assert.Equal("NO_ELIGIBLE_EXECUTOR", ex.Code);
        Assert.Equal(VaultStatus.Draft, vault.Status);
        Assert.Empty(polRepo.Items);
    }

    [Fact]
    public async Task ActivateAsync_WithEligibleExistingAssignment_KeepsAssignmentWithoutRandoming()
    {
        var (sut, vaults, assignments, polRepo, audit, _, emails, clock) = CreateSut();
        var vault = BuildReadyDraftVault();
        vaults.Vaults.Add(vault);
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedByUserId = 10,
            AssignedAt = clock.UtcNow.AddDays(-1),
        });
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            20, "Exec 20", "e20@test.dev", UserStatus.Active, null, true, false, false, 1, false, true));

        var result = await sut.ActivateAsync(1);

        Assert.Equal(5, result.ExecutorAssignmentId);
        Assert.Equal(20, result.AssignedExecutorId);
        Assert.Equal("Active", result.ExecutorAssignmentStatus);
        Assert.Single(assignments.Assignments);
        Assert.Single(polRepo.Items);
        Assert.DoesNotContain(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Empty(emails.Enqueued);
    }

    [Fact]
    public async Task ActivateAsync_WithIneligibleExistingAssignment_ReplacesAndRandomlyAssignsNewExecutor()
    {
        var (sut, vaults, assignments, _, _, audit, tx, emails, clock) = CreateSut();
        var vault = BuildReadyDraftVault();
        vaults.Vaults.Add(vault);
        var stale = new ExecutorAssignment
        {
            ExecutorAssignmentId = 5,
            VaultId = 1,
            ExecutorId = 20,
            Status = ExecutorAssignmentStatus.Pending,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedByUserId = 10,
            AssignedAt = clock.UtcNow.AddDays(-1),
        };
        assignments.Assignments.Add(stale);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            20, "Exec 20", "e20@test.dev", UserStatus.Locked, null, true, false, false, 1, false, true));
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, "Exec 21", "e21@test.dev", UserStatus.Active, null, true, false, false, 0, false, false));

        var saveBefore = tx.SaveChangesCallCount;
        var result = await sut.ActivateAsync(1);

        Assert.Equal(ExecutorAssignmentStatus.Replaced, stale.Status);
        Assert.True(assignments.SaveChangesAtLastAdd > saveBefore);
        Assert.Equal(21, result.AssignedExecutorId);
        Assert.Equal("Pending", result.ExecutorAssignmentStatus);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.ExecutorRandomAssigned);
        Assert.Equal(2, emails.Enqueued.Count);
    }

    [Fact]
    public async Task ActivateAsync_NoActiveAssetsWrongStateOrOtherOwner_ThrowsExpectedExceptions()
    {
        var (sut, vaults, _, _, _, _, _, _) = CreateSut(currentUserId: 10);
        var emptyVault = BuildReadyDraftVault(vaultId: 1);
        emptyVault.DigitalAssets.Clear();
        vaults.Vaults.Add(emptyVault);

        var ex422 = await Assert.ThrowsAsync<BusinessRuleException>(() => sut.ActivateAsync(1));
        Assert.Equal("VAULT_NO_ACTIVE_ASSETS", ex422.Code);

        var activeVault = BuildReadyDraftVault(vaultId: 2);
        activeVault.Status = VaultStatus.Active;
        vaults.Vaults.Add(activeVault);

        var ex409 = await Assert.ThrowsAsync<ConflictException>(() => sut.ActivateAsync(2));
        Assert.Equal("VAULT_INVALID_STATE", ex409.Code);

        var otherVault = BuildReadyDraftVault(vaultId: 3, ownerId: 999);
        vaults.Vaults.Add(otherVault);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.ActivateAsync(3));
    }
}
