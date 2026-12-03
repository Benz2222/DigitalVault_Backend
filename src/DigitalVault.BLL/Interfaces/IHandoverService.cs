using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;

namespace DigitalVault.BLL.Interfaces;

public interface IHandoverService
{
    Task<HandoverCaseSummaryDto> OpenByExecutorAsync(int assignmentId, CancellationToken ct = default);

    Task<PagedResult<HandoverCaseSummaryDto>> GetExecutorCasesAsync(
        string? status, int page, int pageSize, CancellationToken ct = default);

    Task<HandoverCaseDetailDto> GetExecutorCaseDetailAsync(int caseId, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> AcceptCaseAsync(int caseId, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> DeclineCaseAsync(int caseId, DeclineCaseRequest request, CancellationToken ct = default);

    Task<HandoverDocumentDto> UploadDeathCertificateAsync(
        int caseId, UploadHandoverDocumentRequest request, CancellationToken ct = default);

    Task<HandoverDocumentDto> UploadDocumentAsync(
        int caseId, UploadHandoverDocumentRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<HandoverDocumentDto>> GetExecutorDocumentsAsync(int caseId, CancellationToken ct = default);

    Task<HandoverFileDownloadDto> DownloadExecutorDocumentAsync(
        int caseId, int documentId, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> SubmitForLegalReviewAsync(
        int caseId, SubmitHandoverRequest request, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> CompleteCaseAsync(
        int caseId, CompleteHandoverRequest request, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> CompleteCaseAsync(
        int caseId, CompleteHandoverRequest request, UploadHandoverDocumentRequest? completionReport, CancellationToken ct = default);

    Task<IReadOnlyList<CaseTimelineEntryDto>> GetTimelineAsync(int caseId, CancellationToken ct = default);

    Task<int> ProcessExpiredCaseAcceptancesAsync(CancellationToken ct = default);

    Task<int> ProcessPendingReleasesAsync(CancellationToken ct = default);
}
