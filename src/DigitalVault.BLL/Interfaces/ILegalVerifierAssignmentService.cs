using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Interfaces;

public sealed record LegalVerifierAssignmentResult(
    LegalVerification Verification,
    string VerifierEmail,
    string VerifierName);

public interface ILegalVerifierAssignmentService
{
    Task<LegalVerifierAssignmentResult> AssignForSubmissionAsync(
        HandoverRequest request,
        string? submissionNote,
        int? actorUserId,
        CancellationToken ct = default);

    Task RecordAssignmentFailedAsync(
        int requestId,
        int? actorUserId,
        CancellationToken ct = default);
}
