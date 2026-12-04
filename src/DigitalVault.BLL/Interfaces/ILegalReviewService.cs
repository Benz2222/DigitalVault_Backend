using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;

namespace DigitalVault.BLL.Interfaces;

/// <summary>LegalVerifier workflow: review assigned cases, verify documents, sign/approve, reject, request info, and view history.</summary>
public interface ILegalReviewService
{
    Task<PagedResult<LegalCaseSummaryDto>> GetAssignedCasesAsync(
        string? status, int page, int pageSize, CancellationToken ct = default);

    Task<LegalCaseDetailDto> GetCaseDetailAsync(int caseId, CancellationToken ct = default);

    Task<IReadOnlyList<HandoverDocumentDto>> GetDocumentsAsync(int caseId, CancellationToken ct = default);

    Task<HandoverFileDownloadDto> DownloadDocumentAsync(int caseId, int documentId, CancellationToken ct = default);

    Task<VerifySignatureResultDto> VerifyDocumentSignatureAsync(int caseId, int documentId, CancellationToken ct = default);

    Task<LegalDecisionResultDto> ApproveAsync(int caseId, ApproveCaseRequest request, CancellationToken ct = default);

    Task<LegalDecisionResultDto> RejectAsync(int caseId, RejectCaseRequest request, CancellationToken ct = default);

    Task<LegalDecisionResultDto> RequestAdditionalInfoAsync(
        int caseId, RequestAdditionalInfoRequest request, CancellationToken ct = default);

    Task<PagedResult<LegalHistoryItemDto>> GetHistoryAsync(
        string? decision, int page, int pageSize, CancellationToken ct = default);
}
