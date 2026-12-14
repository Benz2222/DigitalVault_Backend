using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class OwnerHaltServiceTests
{
    private static (
        OwnerHaltService Sut,
        FakeHandoverRequestRepository Handovers,
        FakeLegalVerificationRepository LegalVerifications,
        FakeProofOfLifeRepository PolRepo,
        FakeUserRepository Users,
        FakeOtpChallengeRepository OtpRepo,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeEmailDispatcher Emails,
        FakeClock Clock)
        CreateSut(int currentUserId = 10)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = currentUserId };
        var handovers = new FakeHandoverRequestRepository();
        var legalVerifications = new FakeLegalVerificationRepository();
        var polRepo = new FakeProofOfLifeRepository();
        var users = new FakeUserRepository();
        var otpRepo = new FakeOtpChallengeRepository(() => clock.UtcNow);
        var otp = new OtpService(otpRepo, new FakeRandomProvider(123456), Options.Create(HandoverTestOptions.DefaultOtp));
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();

        users.Users.Add(new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active });

        var sut = new OwnerHaltService(
            handovers,
            legalVerifications,
            polRepo,
            users,
            otpRepo,
            otp,
            notifications,
            audit,
            tx,
            emails,
            currentUser,
            clock,
            Options.Create(HandoverTestOptions.DefaultOtp));

        return (sut, handovers, legalVerifications, polRepo, users, otpRepo, notifRepo, audit, emails, clock);
    }

    [Fact]
    public async Task RequestStepUp_And_HaltCase_ValidOtp_CancelsCaseResetsVaultAndPol()
    {
        var (sut, handovers, legalVerifications, polRepo, _, _, notifRepo, audit, emails, clock) = CreateSut();
        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var exec = new User { UserId = 20, FullName = "Exec", Email = "exec@test.dev", Status = UserStatus.Active };
        var verifier = new User { UserId = 30, FullName = "Verifier", Email = "ver@test.dev", Status = UserStatus.Active };
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault", Status = VaultStatus.UnderHandover, Owner = owner };
        var request = new HandoverRequest
        {
            RequestId = 50,
            VaultId = 1,
            ExecutorId = 20,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.DeadManSwitch,
            Status = HandoverRequestStatus.Pending_Legal,
            InitiatedAt = clock.UtcNow.AddDays(-2),
            Vault = vault,
            Executor = exec,
        };
        handovers.Requests.Add(request);
        legalVerifications.Verifications.Add(new LegalVerification
        {
            VerificationId = 7,
            RequestId = 50,
            VerifierId = 30,
            Round = 1,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            Verifier = verifier,
        });
        var pol = new ProofOfLife
        {
            CheckId = 1,
            UserId = 10,
            FrequencyDays = 90,
            GracePeriodDays = 30,
            LastPingAt = clock.UtcNow.AddDays(-130),
            NextPingDue = clock.UtcNow.AddDays(-40),
            Status = ProofOfLifeStatus.Triggered,
            MissedCount = 2,
        };
        polRepo.Items.Add(pol);

        var stepUp = await sut.RequestHaltStepUpAsync();
        Assert.Equal(clock.UtcNow.AddMinutes(10), stepUp.ExpiresAt);
        Assert.Single(emails.Enqueued);

        var halted = await sut.HaltCaseAsync(50, new HaltCaseRequest("I am alive", "123456"));

        Assert.Equal("Cancelled", halted.Status);
        Assert.Equal("Active", halted.VaultStatus);
        Assert.Equal(HandoverRequestStatus.Cancelled, request.Status);
        Assert.Equal(10, request.CancelledByUserId);
        Assert.Equal("I am alive", request.CancelReason);
        Assert.Equal(VaultStatus.Active, vault.Status);
        Assert.Equal(ProofOfLifeStatus.Active, pol.Status);
        Assert.Equal(0, pol.MissedCount);
        Assert.Equal(clock.UtcNow.AddDays(90), pol.NextPingDue);
        Assert.Single(handovers.Histories);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverHalted);
        Assert.Contains(notifRepo.Items, n => n.UserId == 20 && n.Type == "HandoverHalted");
        Assert.Contains(notifRepo.Items, n => n.UserId == 30 && n.Type == "HandoverHalted");
        Assert.Equal(3, emails.Enqueued.Count); // step-up OTP + executor + verifier
    }

    [Fact]
    public async Task HaltCaseAsync_WrongOtp_ThrowsValidationExceptionAndPersistsAttemptCount()
    {
        var (sut, handovers, _, _, _, otpRepo, _, _, _, clock) = CreateSut();
        handovers.Requests.Add(new HandoverRequest
        {
            RequestId = 50,
            VaultId = 1,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.DeadManSwitch,
            Status = HandoverRequestStatus.Pending_Executor,
            InitiatedAt = clock.UtcNow,
            Vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault", Status = VaultStatus.UnderHandover },
        });

        await sut.RequestHaltStepUpAsync();
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            sut.HaltCaseAsync(50, new HaltCaseRequest("False alarm", "999999")));

        Assert.Equal("INVALID_OTP", ex.Code);
        Assert.Equal(1, otpRepo.Challenges[0].AttemptCount);
        Assert.Equal(HandoverRequestStatus.Pending_Executor, handovers.Requests[0].Status);
    }

    [Fact]
    public async Task HaltCaseAsync_WhenReleased_ThrowsConflict409()
    {
        var (sut, handovers, _, _, _, _, _, _, _, clock) = CreateSut();
        handovers.Requests.Add(new HandoverRequest
        {
            RequestId = 50,
            VaultId = 1,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.DeadManSwitch,
            Status = HandoverRequestStatus.In_Progress,
            InitiatedAt = clock.UtcNow,
            Vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault", Status = VaultStatus.UnderHandover },
        });

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            sut.HaltCaseAsync(50, new HaltCaseRequest("Too late", "123456")));

        Assert.Equal("HANDOVER_INVALID_STATE", ex.Code);
    }

    [Fact]
    public async Task HaltCaseAsync_WhenApprovedButNotReleased_CancelsCaseAndReopensVault()
    {
        var (sut, handovers, _, _, _, _, _, audit, _, clock) = CreateSut();
        var vault = new Vault { VaultId = 1, OwnerId = 10, VaultName = "Vault", Status = VaultStatus.UnderHandover };
        var request = new HandoverRequest
        {
            RequestId = 50,
            VaultId = 1,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.DeadManSwitch,
            Status = HandoverRequestStatus.Approved,
            InitiatedAt = clock.UtcNow,
            Vault = vault,
        };
        handovers.Requests.Add(request);

        await sut.RequestHaltStepUpAsync();
        var halted = await sut.HaltCaseAsync(50, new HaltCaseRequest("I am alive", "123456"));

        Assert.Equal("Cancelled", halted.Status);
        Assert.Equal(HandoverRequestStatus.Cancelled, request.Status);
        Assert.Equal(VaultStatus.Active, vault.Status);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.HandoverHalted);
    }

    [Fact]
    public async Task RequestStepUp_WithinCooldown_DoesNotSendDuplicateEmail()
    {
        var (sut, _, _, _, _, _, _, _, emails, clock) = CreateSut();

        var first = await sut.RequestHaltStepUpAsync();
        Assert.Single(emails.Enqueued);

        clock.UtcNow = clock.UtcNow.AddSeconds(30);
        var second = await sut.RequestHaltStepUpAsync();
        Assert.Equal(first.ExpiresAt, second.ExpiresAt);
        Assert.Single(emails.Enqueued);
    }

    [Fact]
    public async Task HaltCaseAsync_ForAnotherOwnersCase_ThrowsNotFound404()
    {
        var (sut, handovers, _, _, _, _, _, _, _, clock) = CreateSut(currentUserId: 10);
        handovers.Requests.Add(new HandoverRequest
        {
            RequestId = 51,
            VaultId = 2,
            CaseNumber = "HC-2026-000051",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
            InitiatedAt = clock.UtcNow,
            Vault = new Vault { VaultId = 2, OwnerId = 999, VaultName = "Other Vault", Status = VaultStatus.UnderHandover },
        });

        await Assert.ThrowsAsync<NotFoundException>(() =>
            sut.HaltCaseAsync(51, new HaltCaseRequest("IDOR attempt", "123456")));
    }
}
