using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class LegalVerifierAssignmentServiceTests
{
    private static (
        LegalVerifierAssignmentService Sut,
        FakeLegalVerificationRepository Verifications,
        FakeNotificationRepository NotifRepo,
        FakeAuditService Audit,
        FakeClock Clock)
        CreateSut(params int[] randomValues)
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var verifications = new FakeLegalVerificationRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();

        var sut = new LegalVerifierAssignmentService(
            verifications,
            notifRepo,
            notifications,
            audit,
            new FakeRandomProvider(randomValues),
            tx,
            clock,
            Options.Create(HandoverTestOptions.DefaultHandover));

        return (sut, verifications, notifRepo, audit, clock);
    }

    private static VerifierCandidateSnapshot Candidate(int userId, bool eligible = true, int pendingCount = 0)
        => new(
            UserId: userId,
            FullName: $"Verifier {userId}",
            Email: $"verifier{userId}@test.dev",
            Status: eligible ? UserStatus.Active : UserStatus.Locked,
            LockedUntil: null,
            HasLegalVerifierRole: true,
            IsVaultParticipant: false,
            PendingVerificationCount: pendingCount,
            HasActiveSigningKey: true);

    [Fact]
    public async Task AssignForSubmissionAsync_Round1_UsesSystemRandomAndSetsCandidatePoolSize()
    {
        var (sut, verifications, _, audit, _) = CreateSut(1);
        verifications.Candidates.AddRange([Candidate(101), Candidate(102), Candidate(103)]);

        var request = new HandoverRequest
        {
            RequestId = 10,
            VaultId = 5,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
        };

        var result = await sut.AssignForSubmissionAsync(request, "Initial submit", actorUserId: 20);

        Assert.Equal(1, result.Verification.Round);
        Assert.Equal(102, result.Verification.VerifierId);
        Assert.Equal(VerifierAssignmentMethod.SystemRandom, result.Verification.AssignmentMethod);
        Assert.Equal(3, result.Verification.CandidatePoolSize);
        Assert.Equal(LegalVerificationStatus.Pending, result.Verification.Status);
        Assert.Equal("Initial submit", result.Verification.SubmissionNote);
        Assert.Contains(audit.Entries, e => e.Action == AuditActions.LegalVerifierAssigned && e.Result == AuditResults.Success);
    }

    [Fact]
    public async Task AssignForSubmissionAsync_Round2_RetainsPreviousVerifierWhenStillEligible()
    {
        var (sut, verifications, _, _, clock) = CreateSut(0);
        verifications.Candidates.AddRange([Candidate(101), Candidate(102)]);
        verifications.Verifications.Add(new LegalVerification
        {
            VerificationId = 1,
            RequestId = 10,
            VerifierId = 102,
            Round = 1,
            Status = LegalVerificationStatus.Additional_Info,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 2,
            SubmittedAt = clock.UtcNow.AddDays(-2),
            ReviewedAt = clock.UtcNow.AddDays(-1),
        });

        var request = new HandoverRequest
        {
            RequestId = 10,
            VaultId = 5,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Additional_Info,
        };

        var result = await sut.AssignForSubmissionAsync(request, "Added document", actorUserId: 20);

        Assert.Equal(2, result.Verification.Round);
        Assert.Equal(102, result.Verification.VerifierId);
        Assert.Equal(VerifierAssignmentMethod.PreviousRoundRetained, result.Verification.AssignmentMethod);
        Assert.Null(result.Verification.CandidatePoolSize);
    }

    [Fact]
    public async Task AssignForSubmissionAsync_Round2_FallsBackToSystemRandomWhenPreviousVerifierIneligible()
    {
        var (sut, verifications, _, _, clock) = CreateSut(0);
        verifications.Candidates.AddRange([Candidate(101), Candidate(102, eligible: false)]);
        verifications.Verifications.Add(new LegalVerification
        {
            VerificationId = 1,
            RequestId = 10,
            VerifierId = 102,
            Round = 1,
            Status = LegalVerificationStatus.Additional_Info,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            CandidatePoolSize = 2,
            SubmittedAt = clock.UtcNow.AddDays(-2),
        });

        var request = new HandoverRequest
        {
            RequestId = 10,
            VaultId = 5,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Additional_Info,
        };

        var result = await sut.AssignForSubmissionAsync(request, "Resubmitted", actorUserId: 20);

        Assert.Equal(2, result.Verification.Round);
        Assert.Equal(101, result.Verification.VerifierId);
        Assert.Equal(VerifierAssignmentMethod.SystemRandom, result.Verification.AssignmentMethod);
        Assert.Equal(1, result.Verification.CandidatePoolSize);
    }

    [Fact]
    public async Task AssignForSubmissionAsync_NoEligibleVerifier_Throws422AuditsFailureAndNotifiesAdmin()
    {
        var (sut, verifications, notifRepo, audit, _) = CreateSut();
        verifications.Candidates.Add(Candidate(101, eligible: false));

        var request = new HandoverRequest
        {
            RequestId = 10,
            VaultId = 5,
            CaseNumber = "HC-2026-000001",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Draft,
        };

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.AssignForSubmissionAsync(request, "Submit", actorUserId: 20));

        Assert.Equal(LegalVerifierAssignmentService.NoEligibleLegalVerifierCode, ex.Code);
        Assert.Contains(audit.Entries, e =>
            e.Action == AuditActions.LegalVerifierAssignmentFailed && e.Result == AuditResults.Failure);
        Assert.Contains(notifRepo.Items, n =>
            n.UserId == 900 && n.Type == "LegalVerifierAssignmentFailed");
    }
}
