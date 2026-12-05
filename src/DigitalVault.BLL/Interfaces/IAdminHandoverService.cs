using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Handover;

namespace DigitalVault.BLL.Interfaces;

public interface IAdminHandoverService
{
    Task<PagedResult<HandoverCaseSummaryDto>> ListCasesAsync(
        string? status, int page, int pageSize, CancellationToken ct = default);

    Task<HandoverCaseDetailDto> GetCaseDetailAsync(int caseId, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> ReassignExecutorAsync(
        int caseId, AdminReassignExecutorRequest request, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> ReassignVerifierAsync(
        int caseId, AdminReassignVerifierRequest request, CancellationToken ct = default);

    Task<HandoverCaseSummaryDto> CancelCaseAsync(
        int caseId, AdminCancelCaseRequest request, CancellationToken ct = default);
}
