using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Workflow;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using DigitalVault.DAL.BlobStorage;

namespace DigitalVault.Tests.Unit;

public sealed class HandoverFoundationUnitTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorAccept, HandoverRequestStatus.Draft)]
    [InlineData(HandoverRequestStatus.Pending_Executor, HandoverAction.ExecutorDecline, HandoverRequestStatus.Declined)]
    [InlineData(HandoverRequestStatus.Draft, HandoverAction.SubmitForLegalReview, HandoverRequestStatus.Pending_Legal)]
    [InlineData(HandoverRequestStatus.Additional_Info, HandoverAction.SubmitForLegalReview, HandoverRequestStatus.Pending_Legal)]
    [InlineData(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierApprove, HandoverRequestStatus.Approved)]
    [InlineData(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierRequestInfo, HandoverRequestStatus.Additional_Info)]
    [InlineData(HandoverRequestStatus.Pending_Legal, HandoverAction.VerifierReject, HandoverRequestStatus.Rejected)]
    [InlineData(HandoverRequestStatus.Approved, HandoverAction.ReleaseGrants, HandoverRequestStatus.In_Progress)]
    [InlineData(HandoverRequestStatus.In_Progress, HandoverAction.CompleteHandover, HandoverRequestStatus.Completed)]
    [InlineData(HandoverRequestStatus.Pending_Legal, HandoverAction.OwnerHalt, HandoverRequestStatus.Cancelled)]
    [InlineData(HandoverRequestStatus.In_Progress, HandoverAction.AdminCancel, HandoverRequestStatus.Cancelled)]
    public void HandoverStateMachine_ValidTransitions_ReturnExpectedNextStatus(
        HandoverRequestStatus from, HandoverAction action, HandoverRequestStatus expected)
    {
        var next = HandoverStateMachine.EnsureCanTransition(from, action);
        Assert.Equal(expected, next);
    }

    [Theory]
    [InlineData(HandoverRequestStatus.Approved, HandoverAction.OwnerHalt)]
    [InlineData(HandoverRequestStatus.In_Progress, HandoverAction.OwnerHalt)]
    [InlineData(HandoverRequestStatus.Completed, HandoverAction.AdminCancel)]
    [InlineData(HandoverRequestStatus.Rejected, HandoverAction.SubmitForLegalReview)]
    [InlineData(HandoverRequestStatus.Draft, HandoverAction.VerifierApprove)]
    public void HandoverStateMachine_InvalidTransitions_ThrowConflictWithHandoverInvalidState(
        HandoverRequestStatus from, HandoverAction action)
    {
        var ex = Assert.Throws<ConflictException>(() => HandoverStateMachine.EnsureCanTransition(from, action));
        Assert.Equal("HANDOVER_INVALID_STATE", ex.Code);
    }

    [Fact]
    public void ExecutorEligibilityRules_ValidatesAllSevenConditions()
    {
        var valid = new ExecutorCandidateSnapshot(
            UserId: 10,
            FullName: "Exec",
            Email: "exec@test.dev",
            Status: UserStatus.Active,
            LockedUntil: null,
            HasExecutorRole: true,
            IsVaultOwner: false,
            IsVaultBeneficiary: false,
            OpenAssignmentCount: 2,
            HasEndedAssignmentOnVault: false,
            HasOpenAssignmentOnVault: false);

        Assert.True(ExecutorEligibilityRules.Evaluate(valid, 10, Now).IsEligible);

        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { HasExecutorRole = false }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { Status = UserStatus.PendingVerification }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { LockedUntil = Now.AddMinutes(5) }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { IsVaultOwner = true }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { IsVaultBeneficiary = true }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { HasEndedAssignmentOnVault = true }, 10, Now).IsEligible);
        Assert.False(ExecutorEligibilityRules.Evaluate(valid with { OpenAssignmentCount = 10 }, 10, Now).IsEligible);
    }

    [Fact]
    public void LegalVerifierEligibilityRules_ValidatesAllConditions()
    {
        var valid = new VerifierCandidateSnapshot(
            UserId: 20,
            FullName: "Verifier",
            Email: "verifier@test.dev",
            Status: UserStatus.Active,
            LockedUntil: null,
            HasLegalVerifierRole: true,
            IsVaultParticipant: false,
            PendingVerificationCount: 1,
            HasActiveSigningKey: true);

        Assert.True(LegalVerifierEligibilityRules.Evaluate(valid, 10, Now).IsEligible);

        Assert.False(LegalVerifierEligibilityRules.Evaluate(valid with { HasLegalVerifierRole = false }, 10, Now).IsEligible);
        Assert.False(LegalVerifierEligibilityRules.Evaluate(valid with { Status = UserStatus.Locked }, 10, Now).IsEligible);
        Assert.False(LegalVerifierEligibilityRules.Evaluate(valid with { LockedUntil = Now.AddMinutes(5) }, 10, Now).IsEligible);
        Assert.True(LegalVerifierEligibilityRules.Evaluate(valid with { HasActiveSigningKey = false }, 10, Now).IsEligible);
        Assert.False(LegalVerifierEligibilityRules.Evaluate(valid with { IsVaultParticipant = true }, 10, Now).IsEligible);
        Assert.False(LegalVerifierEligibilityRules.Evaluate(valid with { PendingVerificationCount = 10 }, 10, Now).IsEligible);
    }

    [Fact]
    public async Task FileValidationRules_AcceptsValidPdf_AndRejectsOversizeOrSpoofedFiles()
    {
        var pdfBytes = "%PDF-1.7\nsample"u8.ToArray();
        await using var stream = new MemoryStream(pdfBytes);
        var validated = await FileValidationRules.ValidateAndReadAsync(
            stream, "death-cert.pdf", "application/pdf", pdfBytes.Length, 1024);

        Assert.Equal("death-cert.pdf", validated.SafeFileName);
        Assert.Equal("application/pdf", validated.ContentType);
        Assert.Equal(64, validated.Sha256Hex.Length);
        Assert.Equal(validated.Sha256Hex.ToLowerInvariant(), validated.Sha256Hex);

        await using var oversizeStream = new MemoryStream(new byte[200]);
        var oversize = await Assert.ThrowsAsync<PayloadTooLargeException>(() =>
            FileValidationRules.ValidateAndReadAsync(oversizeStream, "big.pdf", "application/pdf", 200, 100));
        Assert.Equal(FileValidationRules.FileTooLargeCode, oversize.Code);

        await using var spoofedStream = new MemoryStream(Encoding.UTF8.GetBytes("not-a-pdf"));
        var unsupported = await Assert.ThrowsAsync<UnsupportedMediaTypeException>(() =>
            FileValidationRules.ValidateAndReadAsync(spoofedStream, "fake.pdf", "application/pdf", 9, 1024));
        Assert.Equal(FileValidationRules.UnsupportedMediaTypeCode, unsupported.Code);
    }

    [Fact]
    public async Task FileValidationRules_AcceptsPngAndJpeg_RejectsSpoofedLengthEmptyAndExtensionMismatch()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01 };
        await using (var pngStream = new MemoryStream(pngBytes))
        {
            var png = await FileValidationRules.ValidateAndReadAsync(
                pngStream, "../../folder/scan.PNG", "image/png; charset=binary", pngBytes.Length, 1024);
            Assert.Equal("scan.PNG", png.SafeFileName);
            Assert.Equal("image/png", png.ContentType);
        }

        var jpgBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00 };
        await using (var jpgStream = new MemoryStream(jpgBytes))
        {
            var jpg = await FileValidationRules.ValidateAndReadAsync(
                jpgStream, "photo.jpeg", "image/jpeg", jpgBytes.Length, 1024);
            Assert.Equal("image/jpeg", jpg.ContentType);
        }

        // Declared size smaller than actual stream > maxFileSizeBytes must still throw 413
        var actualOversize = new byte[200];
        "%PDF-"u8.CopyTo(actualOversize);
        await using (var spoofedSizeStream = new MemoryStream(actualOversize))
        {
            var ex413 = await Assert.ThrowsAsync<PayloadTooLargeException>(() =>
                FileValidationRules.ValidateAndReadAsync(spoofedSizeStream, "big.pdf", "application/pdf", 50, 100));
            Assert.Equal(FileValidationRules.FileTooLargeCode, ex413.Code);
        }

        // Extension / MIME mismatch or disallowed extension (.txt) -> 415
        await using (var mismatchStream = new MemoryStream(pngBytes))
        {
            await Assert.ThrowsAsync<UnsupportedMediaTypeException>(() =>
                FileValidationRules.ValidateAndReadAsync(mismatchStream, "scan.png", "application/pdf", pngBytes.Length, 1024));
        }

        await using (var txtStream = new MemoryStream("hello"u8.ToArray()))
        {
            await Assert.ThrowsAsync<UnsupportedMediaTypeException>(() =>
                FileValidationRules.ValidateAndReadAsync(txtStream, "note.txt", "text/plain", 5, 1024));
        }

        // Empty file -> ValidationException
        await using (var emptyStream = new MemoryStream())
        {
            await Assert.ThrowsAsync<ValidationException>(() =>
                FileValidationRules.ValidateAndReadAsync(emptyStream, "empty.pdf", "application/pdf", 0, 1024));
        }
    }

    [Theory]
    [InlineData(HandoverAction.OpenPendingExecutor, HandoverRequestStatus.Pending_Executor)]
    [InlineData(HandoverAction.OpenCollectingEvidence, HandoverRequestStatus.Draft)]
    public void HandoverStateMachine_CanOpen_ReturnsExpectedInitialStatus(
        HandoverAction action, HandoverRequestStatus expected)
    {
        Assert.True(HandoverStateMachine.CanOpen(action));
        Assert.Equal(expected, HandoverStateMachine.EnsureCanOpen(action));
    }

    [Fact]
    public void HandoverStateMachine_InvalidOpenAction_ThrowsConflict()
    {
        Assert.False(HandoverStateMachine.CanOpen(HandoverAction.VerifierApprove));
        var ex = Assert.Throws<ConflictException>(() => HandoverStateMachine.EnsureCanOpen(HandoverAction.VerifierApprove));
        Assert.Equal("HANDOVER_INVALID_STATE", ex.Code);
    }

    [Fact]
    public async Task LocalHandoverBlobStorage_SavesReadsDeletes_AndBlocksTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dv-storage-test-{Guid.NewGuid():N}");
        try
        {
            var storage = new LocalHandoverBlobStorage(root);
            var payload = new byte[] { 1, 2, 3, 4, 5 };

            await using (var input = new MemoryStream(payload))
            {
                await storage.SaveAsync("handover/req1/blob.enc", input);
            }

            Assert.True(await storage.ExistsAsync("handover/req1/blob.enc"));

            await using (var read = await storage.OpenReadAsync("handover/req1/blob.enc"))
            using (var ms = new MemoryStream())
            {
                await read.CopyToAsync(ms);
                Assert.Equal(payload, ms.ToArray());
            }

            Assert.True(await storage.TryDeleteAsync("handover/req1/blob.enc"));
            Assert.False(await storage.ExistsAsync("handover/req1/blob.enc"));

            await Assert.ThrowsAnyAsync<Exception>(() => storage.ExistsAsync("../escape.txt"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void PagedResult_ComputesTotalPages()
    {
        var page = new PagedResult<int>([1, 2], 1, 2, 5);
        Assert.Equal(3, page.TotalPages);
    }
}
