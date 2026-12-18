using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Admin;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using DigitalVault.Tests.Unit.Handover;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Admin;

public sealed class AdminServicesTests
{
    [Fact]
    public async Task CreateUserAsync_Executor_CreatesProfileRotatesStampAndQueuesSetupEmail()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        var authUsers = new InMemoryBasicUserRepo(usersRepo);
        var refreshRepo = new InMemoryRefreshTokenRepo();
        var otpRepo = new FakeOtpChallengeRepository(() => clock.UtcNow);
        var otp = new OtpService(otpRepo, new FakeRandomProvider(123456), Options.Create(HandoverTestOptions.DefaultOtp));
        var sessions = new SessionIssuer(new StubTokenService(), refreshRepo, currentUser);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new AdminUserService(
            usersRepo, authUsers, otp, sessions, audit, tx, emails, currentUser, clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        var created = await sut.CreateUserAsync(new CreateAdminUserRequest(
            "Le Executor",
            "new.exec@digitalvault.dev",
            RoleNames.Executor,
            new CreateAdminUserProfileInput(MaxActiveCases: 5, IsAcceptingCases: true, LicenseNumber: "LIC-99", Organization: "TrustCo")));

        Assert.Equal("new.exec@digitalvault.dev", created.Email);
        Assert.Equal("Active", created.Status);
        Assert.Equal([RoleNames.Executor], created.Roles);
        Assert.False(created.HasPassword);
        Assert.NotNull(created.ProfessionalProfile);
        Assert.Equal(5, created.ProfessionalProfile!.MaxActiveCases);
        Assert.Equal("LIC-99", created.ProfessionalProfile.LicenseNumber);
        Assert.Single(otpRepo.Challenges, c => c.Purpose == OtpPurpose.PasswordReset);
        Assert.Single(emails.Enqueued);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.AdminUserCreated && e.UserId == 1);
    }

    [Fact]
    public async Task UpdateRolesAsync_SelfRemoveAdmin_AndLockSelf_Throw422()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        usersRepo.SeedUser(1, "admin@digitalvault.dev", RoleNames.Admin);
        var authUsers = new InMemoryBasicUserRepo(usersRepo);
        var refreshRepo = new InMemoryRefreshTokenRepo();
        var otpRepo = new FakeOtpChallengeRepository(() => clock.UtcNow);
        var otp = new OtpService(otpRepo, new FakeRandomProvider(123456), Options.Create(HandoverTestOptions.DefaultOtp));
        var sessions = new SessionIssuer(new StubTokenService(), refreshRepo, currentUser);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new AdminUserService(
            usersRepo, authUsers, otp, sessions, audit, tx, emails, currentUser, clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        var roleEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.UpdateRolesAsync(1, new UpdateUserRolesRequest([RoleNames.Owner])));
        Assert.Equal("CANNOT_REMOVE_OWN_ADMIN_ROLE", roleEx.Code);

        var lockEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.LockUserAsync(1, new LockUserRequest("Self lock attempt")));
        Assert.Equal("CANNOT_LOCK_SELF", lockEx.Code);

        var deleteEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.DeleteUserAsync(1));
        Assert.Equal("CANNOT_DELETE_SELF", deleteEx.Code);
    }

    [Fact]
    public async Task DeleteUserAsync_DisablesUserRevokesTokensDisablesAcceptingCases_AndIsIdempotent()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        var target = usersRepo.SeedUser(2, "exec2@digitalvault.dev", RoleNames.Executor);
        target.ProfessionalProfile = new ProfessionalProfile
        {
            UserId = 2,
            ProfessionType = ProfessionalType.Executor,
            MaxActiveCases = 5,
            IsAcceptingCases = true,
        };
        var initialStamp = target.SecurityStamp;

        var authUsers = new InMemoryBasicUserRepo(usersRepo);
        var refreshRepo = new InMemoryRefreshTokenRepo();
        refreshRepo.Tokens.Add(new RefreshToken
        {
            UserId = 2,
            TokenHash = "tok-del",
            FamilyId = Guid.NewGuid(),
            ExpiresAt = clock.UtcNow.AddDays(5),
            SecurityStamp = initialStamp,
        });
        var otp = new OtpService(new FakeOtpChallengeRepository(() => clock.UtcNow), new FakeRandomProvider(0), Options.Create(HandoverTestOptions.DefaultOtp));
        var sessions = new SessionIssuer(new StubTokenService(), refreshRepo, currentUser);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new AdminUserService(
            usersRepo, authUsers, otp, sessions, audit, tx, emails, currentUser, clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        await sut.DeleteUserAsync(2);

        Assert.Equal(UserStatus.Disabled, target.Status);
        Assert.NotEqual(initialStamp, target.SecurityStamp);
        Assert.False(target.ProfessionalProfile.IsAcceptingCases);
        Assert.All(refreshRepo.Tokens, t => Assert.Equal(RefreshTokenRevokedReason.AdminRevoked, t.RevokedReason));
        Assert.Single(audit.Entries, e => e.Action == AuditActions.AdminUserDeleted && e.EntityId == 2);

        // Idempotent second call succeeds without writing a duplicate audit log.
        await sut.DeleteUserAsync(2);
        Assert.Single(audit.Entries, e => e.Action == AuditActions.AdminUserDeleted && e.EntityId == 2);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.DeleteUserAsync(999));
    }

    [Fact]
    public async Task LockAndUnlockUser_RevokesTokensRotatesStamp_AndUpdatesProfile()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        var target = usersRepo.SeedUser(2, "exec2@digitalvault.dev", RoleNames.Executor);
        var initialStamp = target.SecurityStamp;

        var authUsers = new InMemoryBasicUserRepo(usersRepo);
        var refreshRepo = new InMemoryRefreshTokenRepo();
        refreshRepo.Tokens.Add(new RefreshToken
        {
            UserId = 2,
            TokenHash = "abc",
            FamilyId = Guid.NewGuid(),
            ExpiresAt = clock.UtcNow.AddDays(5),
            SecurityStamp = initialStamp,
        });
        var otp = new OtpService(new FakeOtpChallengeRepository(() => clock.UtcNow), new FakeRandomProvider(0), Options.Create(HandoverTestOptions.DefaultOtp));
        var sessions = new SessionIssuer(new StubTokenService(), refreshRepo, currentUser);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new AdminUserService(
            usersRepo, authUsers, otp, sessions, audit, tx, emails, currentUser, clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        var locked = await sut.LockUserAsync(2, new LockUserRequest("Suspicious activity"));
        Assert.Equal("Locked", locked.Status);
        Assert.NotEqual(initialStamp, target.SecurityStamp);
        Assert.All(refreshRepo.Tokens, t => Assert.Equal(RefreshTokenRevokedReason.AdminRevoked, t.RevokedReason));

        var unlocked = await sut.UnlockUserAsync(2);
        Assert.Equal("Active", unlocked.Status);

        var profile = await sut.UpdateProfessionalProfileAsync(
            2, new UpdateProfessionalProfileRequest(3, false, "NOTARY-7", "LawFirm"));
        Assert.Equal("Executor", profile.ProfessionType);
        Assert.Equal(3, profile.MaxActiveCases);
        Assert.False(profile.IsAcceptingCases);

        // Verify ExecutorEligibilityRules respects IsAcceptingCases = false from B3
        var snapshot = new ExecutorCandidateSnapshot(
            UserId: 2,
            FullName: "Exec 2",
            Email: "exec2@digitalvault.dev",
            Status: UserStatus.Active,
            LockedUntil: null,
            HasExecutorRole: true,
            IsVaultOwner: false,
            IsVaultBeneficiary: false,
            OpenAssignmentCount: 0,
            HasEndedAssignmentOnVault: false,
            HasOpenAssignmentOnVault: false,
            IsAcceptingCases: profile.IsAcceptingCases,
            ProfileMaxActiveCases: profile.MaxActiveCases);

        var eval = ExecutorEligibilityRules.Evaluate(snapshot, 10, clock.UtcNow);
        Assert.False(eval.IsEligible);
    }

    [Fact]
    public async Task UnlockUserAsync_NonLockedUser_ThrowsConflictAndPreservesStatus()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        var pending = usersRepo.SeedUser(2, "pending@digitalvault.dev", RoleNames.Owner);
        pending.Status = UserStatus.PendingVerification;
        var active = usersRepo.SeedUser(3, "active@digitalvault.dev", RoleNames.Owner);
        active.Status = UserStatus.Active;

        var sut = new AdminUserService(
            usersRepo,
            new InMemoryBasicUserRepo(usersRepo),
            new OtpService(new FakeOtpChallengeRepository(() => clock.UtcNow), new FakeRandomProvider(0), Options.Create(HandoverTestOptions.DefaultOtp)),
            new SessionIssuer(new StubTokenService(), new InMemoryRefreshTokenRepo(), currentUser),
            new FakeAuditService(),
            tx,
            new FakeEmailDispatcher(),
            currentUser,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        var pendingEx = await Assert.ThrowsAsync<ConflictException>(() => sut.UnlockUserAsync(pending.UserId));
        Assert.Equal("USER_NOT_LOCKED", pendingEx.Code);
        Assert.Equal(UserStatus.PendingVerification, pending.Status);

        var activeEx = await Assert.ThrowsAsync<ConflictException>(() => sut.UnlockUserAsync(active.UserId));
        Assert.Equal("USER_NOT_LOCKED", activeEx.Code);
        Assert.Equal(UserStatus.Active, active.Status);
    }

    [Fact]
    public async Task UpdateUserAsync_AndResetUserPasswordAsync_BehaveCorrectly()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var usersRepo = new InMemoryAdminUserRepo();
        var target = usersRepo.SeedUser(2, "old.user@digitalvault.dev", RoleNames.Owner);
        var other = usersRepo.SeedUser(3, "other.user@digitalvault.dev", RoleNames.Owner);
        var pending = usersRepo.SeedUser(4, "pending.user@digitalvault.dev", RoleNames.Owner);
        pending.Status = UserStatus.PendingVerification;

        var refreshRepo = new InMemoryRefreshTokenRepo();
        var initialStamp = target.SecurityStamp;
        refreshRepo.Tokens.Add(new RefreshToken
        {
            UserId = target.UserId,
            TokenHash = "tok-1",
            FamilyId = Guid.NewGuid(),
            ExpiresAt = clock.UtcNow.AddDays(7),
            SecurityStamp = initialStamp,
        });

        var otpRepo = new FakeOtpChallengeRepository(() => clock.UtcNow);
        var otp = new OtpService(otpRepo, new FakeRandomProvider(456789), Options.Create(HandoverTestOptions.DefaultOtp));
        var sessions = new SessionIssuer(new StubTokenService(), refreshRepo, currentUser);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        var sut = new AdminUserService(
            usersRepo,
            new InMemoryBasicUserRepo(usersRepo),
            otp,
            sessions,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.UpdateUserAsync(999, new UpdateAdminUserRequest("Missing", "missing@digitalvault.dev")));

        var dupEx = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.UpdateUserAsync(target.UserId, new UpdateAdminUserRequest("Target User", other.Email)));
        Assert.Equal("EMAIL_ALREADY_EXISTS", dupEx.Code);

        var updated = await sut.UpdateUserAsync(
            target.UserId, new UpdateAdminUserRequest("  New Name  ", "  NEW.USER@DigitalVault.Dev "));
        Assert.Equal("New Name", updated.FullName);
        Assert.Equal("new.user@digitalvault.dev", updated.Email);
        Assert.NotEqual(initialStamp, target.SecurityStamp);
        Assert.All(refreshRepo.Tokens, t => Assert.Equal(RefreshTokenRevokedReason.AdminRevoked, t.RevokedReason));
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.AdminUserUpdated && e.EntityId == target.UserId);

        await Assert.ThrowsAsync<NotFoundException>(() => sut.ResetUserPasswordAsync(999));

        var inactiveEx = await Assert.ThrowsAsync<ConflictException>(() => sut.ResetUserPasswordAsync(pending.UserId));
        Assert.Equal("USER_NOT_ACTIVE", inactiveEx.Code);
        Assert.Empty(emails.Enqueued);

        await sut.ResetUserPasswordAsync(target.UserId);
        Assert.Single(otpRepo.Challenges, c => c.UserId == target.UserId && c.Purpose == OtpPurpose.PasswordReset);
        var sentMail = Assert.Single(emails.Enqueued);
        Assert.Equal("new.user@digitalvault.dev", sentMail.ToAddress);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.AdminPasswordResetRequested && e.EntityId == target.UserId);
    }

    [Fact]
    public async Task AdminHandoverService_MasksSecrets_ReassignsAndCancelsWithSignalR()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var vaults = new FakeVaultRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var random = new FakeRandomProvider(0);
        var realtime = new RecordingRealtimeNotifier();
        var options = Options.Create(HandoverTestOptions.DefaultHandover);
        var selection = new ExecutorSelectionService(assignments, vaults, notifRepo, notifications, audit, random, tx, emails, clock, options);

        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var exec1 = new User { UserId = 20, FullName = "Exec 1", Email = "e1@test.dev", Status = UserStatus.Active };
        var exec2 = new User { UserId = 21, FullName = "Exec 2", Email = "e2@test.dev", Status = UserStatus.Active };
        var ben = new User { UserId = 30, FullName = "Ben", Email = "ben@test.dev", Status = UserStatus.Active };

        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = 10,
            Owner = owner,
            VaultName = "Secret Vault",
            Status = VaultStatus.UnderHandover,
            HandoverInstructionsEncrypted = [1, 2, 3],
        };
        var assignMeta = new BeneficiaryAssignment
        {
            AssignmentId = 5,
            AssetId = 100,
            BeneficiaryId = 30,
            Beneficiary = ben,
            Allocation = 100m,
            Status = BeneficiaryAssignmentStatus.Active,
        };
        vault.DigitalAssets.Add(new DigitalAsset
        {
            AssetId = 100,
            VaultId = 1,
            AssetName = "Seed Phrase",
            AssetType = "CryptoWallet",
            Status = AssetStatus.Active,
            EncryptedPayload = [9, 9],
            HandoverInstructionsEncrypted = [8, 8],
            BeneficiaryAssignments = [assignMeta],
        });

        var oldAssignment = new ExecutorAssignment
        {
            ExecutorAssignmentId = 7,
            VaultId = 1,
            ExecutorId = 20,
            Executor = exec1,
            Vault = vault,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
            AssignedAt = clock.UtcNow.AddDays(-2),
        };
        assignments.Assignments.Add(oldAssignment);
        assignments.Candidates.Add(new ExecutorCandidateSnapshot(
            21, exec2.FullName, exec2.Email, UserStatus.Active, null, true, false, false, 0, false, false));

        var grant = new HandoverCase
        {
            HandoverId = 50,
            RequestId = 1,
            AssignmentId = 5,
            Assignment = assignMeta,
            Status = HandoverCaseStatus.In_Progress,
            GrantedAt = clock.UtcNow,
        };
        var req = new HandoverRequest
        {
            RequestId = 1,
            VaultId = 1,
            Vault = vault,
            ExecutorId = 20,
            Executor = exec1,
            CaseNumber = "HC-2026-ADM1",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
            InitiatedAt = clock.UtcNow.AddDays(-1),
            HandoverCases = [grant],
        };
        handovers.Requests.Add(req);

        var adminHandoverRepo = new InMemoryAdminHandoverRepo(handovers);
        var sut = new AdminHandoverService(
            adminHandoverRepo, handovers, assignments, verifications, selection,
            notifications, audit, tx, emails, currentUser, random, clock, options, realtime);

        // Detail masks VaultHandoverInstructions & Asset HandoverInstructions
        var detail = await sut.GetCaseDetailAsync(1);
        Assert.Null(detail.VaultHandoverInstructions);
        Assert.All(detail.Assets, a => Assert.Null(a.HandoverInstructions));

        // Reassign executor Draft -> Pending_Executor
        var reassigned = await sut.ReassignExecutorAsync(1, new AdminReassignExecutorRequest(21, "Executor unresponsive"));
        Assert.Equal("Pending_Executor", reassigned.Status);
        Assert.Equal(21, reassigned.ExecutorId);
        Assert.Equal(ExecutorAssignmentStatus.Replaced, oldAssignment.Status);

        // Reassign verifier sets CandidatePoolSize = null to satisfy DB check constraint
        req.Status = HandoverRequestStatus.Pending_Legal;
        var verifier1 = new User { UserId = 40, FullName = "Verifier One", Email = "v1@test.dev" };
        var pendingVerification = new LegalVerification
        {
            VerificationId = 90,
            RequestId = 1,
            VerifierId = 40,
            Verifier = verifier1,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 2,
            SubmittedAt = clock.UtcNow.AddHours(-2),
        };
        verifications.Verifications.Add(pendingVerification);
        req.LegalVerifications.Add(pendingVerification);
        verifications.Candidates.Add(new VerifierCandidateSnapshot(
            41, "Verifier 2", "v2@test.dev", UserStatus.Active, null, true, false, 0, true));

        var detailWithVerifier = await sut.GetCaseDetailAsync(1);
        Assert.Equal(40, detailWithVerifier.CurrentVerifierId);
        Assert.Equal("Verifier One", detailWithVerifier.CurrentVerifierName);
        var reviewSummary = Assert.Single(detailWithVerifier.Reviews);
        Assert.Equal(40, reviewSummary.VerifierId);
        Assert.Equal("Verifier One", reviewSummary.VerifierName);

        var reassignedVerifier = await sut.ReassignVerifierAsync(1, new AdminReassignVerifierRequest("Verifier overloaded"));
        Assert.Equal("Pending_Legal", reassignedVerifier.Status);
        var pendingVer = Assert.Single(req.LegalVerifications);
        Assert.Equal(41, pendingVer.VerifierId);
        Assert.Equal(VerifierAssignmentMethod.AdminReassigned, pendingVer.AssignmentMethod);
        Assert.Null(pendingVer.CandidatePoolSize);

        // Move to Approved + In_Progress then Admin cancels -> revokes grants & resets Vault Active
        req.Status = HandoverRequestStatus.Approved;
        var cancelled = await sut.CancelCaseAsync(1, new AdminCancelCaseRequest("Court stay order"));
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal(VaultStatus.Active, vault.Status);
        Assert.Equal(HandoverCaseStatus.Cancelled, grant.Status);
        Assert.Equal(["Pending_Executor", "Cancelled"], realtime.Statuses);
    }

    [Fact]
    public async Task GovernanceService_PoliciesAlertsIntegrationsAndAuditWork()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] };
        var govRepo = new InMemoryAdminGovRepo();
        govRepo.Users[1] = new User { UserId = 1, FullName = "Sys Admin", Email = "admin@test.dev" };
        govRepo.Spikes[(AuditActions.LoginFailed, AuditResults.Failure)] = [new AuditSpikeCandidate(22, null, 7)];
        govRepo.Spikes[(AuditActions.DocumentDownloaded, AuditResults.Success)] = [new AuditSpikeCandidate(33, null, 25)];
        govRepo.AuditRows.Add(new AdminAuditLogRow(100, 22, "Bob", "bob@test.dev", clock.UtcNow, AuditActions.LoginFailed, "User", 22, AuditResults.Failure, "1.2.3.4", "Bob"));

        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var statsRepo = new InMemoryAdminHandoverRepo(handovers);
        var sigSvc = new MockSignatureService(clock);
        var audit = new FakeAuditService();

        var sut = new AdminGovernanceService(
            govRepo,
            statsRepo,
            sigSvc,
            audit,
            tx,
            currentUser,
            clock,
            Options.Create(new EncryptionOptions { CurrentKekVersion = 1 }),
            Options.Create(HandoverTestOptions.DefaultPol),
            Options.Create(HandoverTestOptions.DefaultHandover));

        Assert.Equal(5, sut.GetRbacMatrix().Count);

        var updatedEnc = await sut.UpdateEncryptionPolicyAsync(new EncryptionPolicyDto(2, 60, true));
        Assert.Equal(2, updatedEnc.ActiveKekVersion);
        Assert.Equal(2, (await sut.GetEncryptionPolicyAsync()).ActiveKekVersion);

        var raised = await sut.RunSecurityAlertScanAsync();
        Assert.Equal(2, raised);
        Assert.Equal(0, await sut.RunSecurityAlertScanAsync()); // idempotent while open

        var alert = Assert.Single(govRepo.Alerts, a => a.RuleCode == "BRUTE_FORCE_LOGIN");
        var resolved = await sut.ResolveSecurityAlertAsync(alert.AlertId, new ResolveSecurityAlertRequest("Password reset verified."));
        Assert.Equal("Resolved", resolved.Status);
        Assert.Equal("Sys Admin", resolved.ResolvedByName);

        var check = await sut.CheckIntegrationAsync("digital-signature");
        Assert.True(check.Healthy);
        Assert.Equal("DigitalVault.MockSignatureProvider", check.Provider);

        var auditSvc = new AdminAuditService(govRepo);
        var logs = await auditSvc.ListAuditLogsAsync(22, null, null, null, null, null, null, 1, 20);
        var item = Assert.Single(logs.Items);
        Assert.Equal("Bob", item.EntityName);
        var detail = await auditSvc.GetAuditLogAsync(100);
        Assert.Equal(100, detail.LogId);
        Assert.Equal("Bob", detail.EntityName);
    }

    private sealed class FakeEmailChecker(EmailConnectivityResult result, string? provider) : IEmailConnectivityChecker
    {
        public string? Describe() => provider;
        public Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default) => Task.FromResult(result);
    }

    private static AdminGovernanceService NewGovernanceWithEmail(IEmailConnectivityChecker checker)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        return new AdminGovernanceService(
            new InMemoryAdminGovRepo(),
            new InMemoryAdminHandoverRepo(new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount)),
            new MockSignatureService(clock),
            new FakeAuditService(),
            tx,
            new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] },
            clock,
            Options.Create(new EncryptionOptions { CurrentKekVersion = 1 }),
            Options.Create(HandoverTestOptions.DefaultPol),
            Options.Create(HandoverTestOptions.DefaultHandover),
            null,
            checker);
    }

    [Fact]
    public async Task EmailIntegration_Healthy_ReportsProviderAndStatus()
    {
        var sut = NewGovernanceWithEmail(new FakeEmailChecker(
            new EmailConnectivityResult(true, "Healthy", "ok"), "SMTP smtp-relay.brevo.com:587"));

        var listed = Assert.Single(await sut.ListIntegrationsAsync(), i => i.Code == "email");
        Assert.Equal("SMTP smtp-relay.brevo.com:587", listed.Provider);

        var check = await sut.CheckIntegrationAsync("email");
        Assert.True(check.Healthy);
        Assert.Equal("Healthy", check.Status);
    }

    [Fact]
    public async Task EmailIntegration_NotConfigured_IsNotHealthyWithoutThrowing()
    {
        var sut = NewGovernanceWithEmail(new FakeEmailChecker(
            new EmailConnectivityResult(false, "NotConfigured", "not configured"), null));

        var check = await sut.CheckIntegrationAsync("email");
        Assert.False(check.Healthy);
        Assert.Equal("NotConfigured", check.Status);
    }

    [Fact]
    public async Task RuntimePolicyProvider_ResolvesNewestOverridesAndValidatesActiveKek()
    {
        var clock = new FakeClock();
        var govRepo = new InMemoryAdminGovRepo();
        var handoverOptions = Options.Create(new HandoverOptions
        {
            ExecutorAcceptSlaDays = 7,
            ExecutorMaxActiveCases = 10,
            LegalMaxActiveCases = 10,
            CoolingOffHours = 0,
        });
        var polOptions = Options.Create(HandoverTestOptions.DefaultPol);
        var key1 = Convert.ToBase64String(Enumerable.Repeat((byte)1, EncryptionOptions.KeyBytes).ToArray());
        var key2 = Convert.ToBase64String(Enumerable.Repeat((byte)2, EncryptionOptions.KeyBytes).ToArray());
        var encOptions = Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = key1, ["2"] = key2 },
        });
        var encryption = new EncryptionService(encOptions);

        var provider = new RuntimePolicyProvider(govRepo, handoverOptions, polOptions, encOptions);

        // Fallback to static options when SystemSettings is empty
        var initialHandover = await provider.GetHandoverPolicyAsync();
        Assert.Equal(0, initialHandover.CoolingOffHours);
        Assert.Equal(7, initialHandover.ExecutorAcceptSlaDays);

        // DeadManSwitch policy overrides defaults
        govRepo.Settings.Add(new SystemSetting
        {
            Key = AdminGovernanceService.DeadManSwitchPolicyKey,
            Value = "{\"defaultFrequencyDays\":45,\"defaultGracePeriodDays\":15,\"reminderBeforeDays\":4,\"executorAcceptSlaDays\":5,\"coolingOffHours\":12}",
            UpdatedAt = clock.UtcNow,
        });
        var afterDms = await provider.GetHandoverPolicyAsync();
        Assert.Equal(12, afterDms.CoolingOffHours);
        Assert.Equal(5, afterDms.ExecutorAcceptSlaDays);

        // Newer individual key wins over older DeadManSwitch JSON
        govRepo.Settings.Add(new SystemSetting
        {
            Key = "handover.coolingOffHours",
            Value = "36",
            UpdatedAt = clock.UtcNow.AddMinutes(5),
        });
        Assert.Equal(36, (await provider.GetHandoverPolicyAsync()).CoolingOffHours);
        Assert.Equal(36, (await provider.GetDeadManSwitchPolicyAsync()).CoolingOffHours);

        // EncryptionService encrypts under runtime KEK version when configured, and falls back safely otherwise
        var envelopeV1 = encryption.Encrypt("secret"u8, 10, "test", kekVersion: 1);
        var envelopeV2 = encryption.Encrypt("secret"u8, 10, "test", kekVersion: 2);
        var envelopeFallback = encryption.Encrypt("secret"u8, 10, "test", kekVersion: 99);
        Assert.Equal((byte)1, envelopeV1[1]);
        Assert.Equal((byte)2, envelopeV2[1]);
        Assert.Equal((byte)1, envelopeFallback[1]);
        Assert.Equal("secret"u8.ToArray(), encryption.Decrypt(envelopeV1, 10, "test"));
        Assert.Equal("secret"u8.ToArray(), encryption.Decrypt(envelopeV2, 10, "test"));
        Assert.Equal("secret"u8.ToArray(), encryption.Decrypt(envelopeFallback, 10, "test"));

        // AdminGovernanceService updates policy and RuntimePolicyProvider reflects it
        var tx = new FakeTransactionManager();
        var govSvc = new AdminGovernanceService(
            govRepo,
            new InMemoryAdminHandoverRepo(new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount)),
            new MockSignatureService(clock),
            new FakeAuditService(),
            tx,
            new FakeCurrentUser { UserId = 1, Roles = [RoleNames.Admin] },
            clock,
            encOptions,
            polOptions,
            handoverOptions,
            provider);

        var validUpdate = await govSvc.UpdateEncryptionPolicyAsync(new EncryptionPolicyDto(2, 30, true));
        Assert.Equal(2, validUpdate.ActiveKekVersion);
        Assert.Equal(2, (await provider.GetEncryptionPolicyAsync()).ActiveKekVersion);
    }

    private sealed class RecordingRealtimeNotifier : IHandoverRealtimeNotifier
    {
        public List<string> Statuses { get; } = [];
        public Task NotifyMessageReceivedAsync(int caseId, ConversationMessageDto message, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyMessagesReadAsync(int caseId, int readerId, int markedCount, DateTime readAt, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyCaseStatusChangedAsync(int caseId, string status, Guid version, CancellationToken ct = default)
        {
            Statuses.Add(status);
            return Task.CompletedTask;
        }
    }

    private sealed class StubTokenService : ITokenService
    {
        public AccessTokenResult CreateAccessToken(int userId, string email, Guid securityStamp, IEnumerable<string> roles, Guid sessionId, DateTime now)
            => new("access", now.AddMinutes(15));
        public RefreshTokenMaterial CreateRefreshToken(DateTime now)
            => new("raw", "hash", now.AddDays(7));
        public string HashRefreshToken(string rawToken) => "hash";
    }

    private sealed class InMemoryAdminUserRepo : IAdminUserRepository
    {
        public List<User> Users { get; } = [];
        public Dictionary<string, Role> Roles { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            [RoleNames.Admin] = new() { RoleId = 1, RoleName = RoleNames.Admin },
            [RoleNames.Owner] = new() { RoleId = 2, RoleName = RoleNames.Owner },
            [RoleNames.Executor] = new() { RoleId = 3, RoleName = RoleNames.Executor },
            [RoleNames.Beneficiary] = new() { RoleId = 4, RoleName = RoleNames.Beneficiary },
            [RoleNames.LegalVerifier] = new() { RoleId = 5, RoleName = RoleNames.LegalVerifier },
        };
        private int _nextId = 10;

        public User SeedUser(int id, string email, string roleName)
        {
            var u = new User
            {
                UserId = id,
                FullName = email,
                Email = email,
                Status = UserStatus.Active,
                SecurityStamp = Guid.NewGuid(),
            };
            u.Roles.Add(Roles[roleName]);
            Users.Add(u);
            return u;
        }

        public Task<PagedRows<AdminUserRow>> ListUsersAsync(string? role, UserStatus? status, string? search, int page, int pageSize, CancellationToken ct = default)
        {
            var q = Users.AsEnumerable();
            if (!string.IsNullOrEmpty(role)) q = q.Where(u => u.Roles.Any(r => r.RoleName == role));
            if (status.HasValue) q = q.Where(u => u.Status == status.Value);
            var list = q.Select(ToRow).ToList();
            return Task.FromResult(new PagedRows<AdminUserRow>(list.Skip((page - 1) * pageSize).Take(pageSize).ToList(), list.Count));
        }

        public Task<AdminUserRow?> GetUserDetailAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Users.Where(u => u.UserId == userId).Select(ToRow).FirstOrDefault());

        public Task<User?> GetUserForAdminUpdateAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Users.FirstOrDefault(u => u.UserId == userId));

        public Task<IReadOnlyList<Role>> GetRolesByNamesAsync(IReadOnlyCollection<string> roleNames, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Role>>(Roles.Values.Where(r => roleNames.Contains(r.RoleName)).ToList());

        public void AddUser(User user)
        {
            if (user.UserId == 0) user.UserId = _nextId++;
            Users.Add(user);
        }

        public void AddProfessionalProfile(ProfessionalProfile profile) { }

        private static AdminUserRow ToRow(User u) => new(
            u.UserId, u.FullName, u.Email, u.Phone, u.Status, u.CreatedAt, u.UpdatedAt,
            u.Roles.Select(r => r.RoleName).ToList(), u.Authentication is not null, false, u.ProfessionalProfile);
    }

    private sealed class InMemoryBasicUserRepo : IUserRepository
    {
        private readonly InMemoryAdminUserRepo _inner;
        public InMemoryBasicUserRepo(InMemoryAdminUserRepo inner) => _inner = inner;
        public Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct = default)
            => Task.FromResult(_inner.Users.Any(u => string.Equals(u.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase)));
        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct = default) => Task.FromResult<User?>(null);
        public Task<User?> GetByEmailForLoginAsync(string normalizedEmail, CancellationToken ct = default) => Task.FromResult<User?>(null);
        public Task<User?> GetByEmailWithRolesAsync(string normalizedEmail, CancellationToken ct = default) => Task.FromResult<User?>(null);
        public Task<User?> GetByIdWithRolesAsync(int userId, CancellationToken ct = default) => Task.FromResult(_inner.Users.FirstOrDefault(u => u.UserId == userId));
        public Task<UserCredentials?> GetCredentialsByEmailAsync(string normalizedEmail, CancellationToken ct = default) => Task.FromResult<UserCredentials?>(null);
        public Task<UserAuthSnapshot?> GetAuthSnapshotAsync(int userId, Guid sessionId, DateTime now, CancellationToken ct = default) => Task.FromResult<UserAuthSnapshot?>(null);
        public Task<bool> HasEnabledTwoFactorAsync(int userId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<UserCredentials?> GetCredentialsByIdAsync(int userId, CancellationToken ct = default) => Task.FromResult<UserCredentials?>(null);
        public Task<User?> GetByIdForUpdateAsync(int userId, CancellationToken ct = default) => _inner.GetUserForAdminUpdateAsync(userId, ct);
        public void RemoveAuthentication(Authentication authentication) { }
        public Task<Role?> GetRoleByNameAsync(string roleName, CancellationToken ct = default)
            => Task.FromResult(_inner.Roles.TryGetValue(roleName, out var r) ? r : null);
        public void Add(User user) => _inner.AddUser(user);
    }

    private sealed class InMemoryRefreshTokenRepo : IRefreshTokenRepository
    {
        public List<RefreshToken> Tokens { get; } = [];
        public void Add(RefreshToken token) => Tokens.Add(token);
        public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default) => Task.FromResult<RefreshToken?>(null);
        public Task<List<RefreshToken>> GetUnrevokedInFamilyAsync(Guid familyId, CancellationToken ct = default) => Task.FromResult(new List<RefreshToken>());
        public Task<List<RefreshToken>> GetUnrevokedInFamilyForUserAsync(Guid familyId, int userId, CancellationToken ct = default) => Task.FromResult(new List<RefreshToken>());
        public Task<List<RefreshToken>> GetUnrevokedByUserAsync(int userId, CancellationToken ct = default)
            => Task.FromResult(Tokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToList());
        public Task<IReadOnlyList<SessionRecord>> GetActiveSessionsAsync(int userId, DateTime now, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionRecord>>([]);
    }

    private sealed class InMemoryAdminHandoverRepo : IAdminHandoverRepository
    {
        private readonly FakeHandoverRequestRepository _inner;
        public InMemoryAdminHandoverRepo(FakeHandoverRequestRepository inner) => _inner = inner;
        public Task<PagedRows<HandoverRequest>> ListCasesAsync(HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default)
        {
            var q = status.HasValue ? _inner.Requests.Where(r => r.Status == status.Value).ToList() : _inner.Requests.ToList();
            return Task.FromResult(new PagedRows<HandoverRequest>(q, q.Count));
        }
        public Task<HandoverRequest?> GetCaseDetailAsync(int requestId, CancellationToken ct = default)
            => Task.FromResult(_inner.Requests.FirstOrDefault(r => r.RequestId == requestId));
        public Task<HandoverRequest?> GetCaseForInterventionAsync(int requestId, CancellationToken ct = default)
            => Task.FromResult(_inner.Requests.FirstOrDefault(r => r.RequestId == requestId));
        public Task<AdminStatsSnapshot> GetStatsAsync(CancellationToken ct = default)
            => Task.FromResult(new AdminStatsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, _inner.Requests.Count, 0, 0, 0, 0));
    }

    private sealed class InMemoryAdminGovRepo : IAdminGovernanceRepository
    {
        public Dictionary<int, User> Users { get; } = [];
        public List<SystemSetting> Settings { get; } = [];
        public List<SecurityAlert> Alerts { get; } = [];
        public List<IntegrationSetting> Integrations { get; } = [];
        public List<AdminAuditLogRow> AuditRows { get; } = [];
        public Dictionary<(string Action, string? Result), IReadOnlyList<AuditSpikeCandidate>> Spikes { get; } = [];
        private long _nextAlertId = 1;

        public Task<IReadOnlyList<SystemSetting>> ListSettingsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SystemSetting>>(Settings.ToList());
        public Task<SystemSetting?> GetSettingAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Settings.FirstOrDefault(s => s.Key == key));
        public void AddSetting(SystemSetting setting) => Settings.Add(setting);
        public Task<PagedRows<SecurityAlert>> ListAlertsAsync(SecurityAlertSeverity? severity, SecurityAlertStatus? status, int page, int pageSize, CancellationToken ct = default)
            => Task.FromResult(new PagedRows<SecurityAlert>(Alerts.ToList(), Alerts.Count));
        public Task<SecurityAlert?> GetAlertByIdAsync(long alertId, CancellationToken ct = default)
            => Task.FromResult(Alerts.FirstOrDefault(a => a.AlertId == alertId));
        public Task LoadAlertResolverAsync(SecurityAlert alert, CancellationToken ct = default)
        {
            if (alert.ResolvedBy.HasValue && alert.ResolvedByNavigation is null
                && Users.TryGetValue(alert.ResolvedBy.Value, out var resolver))
            {
                alert.ResolvedByNavigation = resolver;
            }

            return Task.CompletedTask;
        }
        public Task<bool> HasOpenAlertAsync(string ruleCode, int? userId, int? vaultId, CancellationToken ct = default)
            => Task.FromResult(Alerts.Any(a => a.RuleCode == ruleCode && a.Status == SecurityAlertStatus.Open && a.UserId == userId && a.VaultId == vaultId));
        public void AddAlert(SecurityAlert alert)
        {
            if (alert.AlertId == 0) alert.AlertId = _nextAlertId++;
            Alerts.Add(alert);
        }
        public Task<IReadOnlyList<AuditSpikeCandidate>> GetAuditSpikesByUserAsync(IReadOnlyCollection<string> actions, string? requiredResult, DateTime sinceUtc, int minCount, CancellationToken ct = default)
        {
            var matched = new List<AuditSpikeCandidate>();
            foreach (var action in actions)
            {
                if (Spikes.TryGetValue((action, requiredResult), out var list))
                {
                    matched.AddRange(list);
                }
            }
            return Task.FromResult<IReadOnlyList<AuditSpikeCandidate>>(matched);
        }
        public Task<IReadOnlyList<IntegrationSetting>> ListIntegrationsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<IntegrationSetting>>(Integrations.ToList());
        public Task<IntegrationSetting?> GetIntegrationAsync(string code, CancellationToken ct = default)
            => Task.FromResult(Integrations.FirstOrDefault(i => i.Code == code));
        public void AddIntegration(IntegrationSetting integration) => Integrations.Add(integration);
        public Task<PagedRows<AdminAuditLogRow>> ListAuditLogsAsync(int? actorUserId, string? action, string? entityType, int? entityId, string? outcome, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct = default)
        {
            var q = AuditRows.Where(r => !actorUserId.HasValue || r.UserId == actorUserId.Value).ToList();
            return Task.FromResult(new PagedRows<AdminAuditLogRow>(q, q.Count));
        }
        public Task<AdminAuditLogRow?> GetAuditLogByIdAsync(long logId, CancellationToken ct = default)
            => Task.FromResult(AuditRows.FirstOrDefault(r => r.LogId == logId));
    }
}
