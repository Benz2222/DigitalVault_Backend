using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record AdminStatsSnapshot(
    int TotalUsers,
    int ActiveUsers,
    int LockedUsers,
    int TotalVaults,
    int ActiveVaults,
    int UnderHandoverVaults,
    int ReleasedVaults,
    int ClosedVaults,
    int TotalHandoverCases,
    int OpenHandoverCases,
    int PendingLegalCases,
    int CompletedHandoverCases,
    int OpenSecurityAlerts);

public interface IAdminHandoverRepository
{
    Task<PagedRows<HandoverRequest>> ListCasesAsync(
        HandoverRequestStatus? status, int page, int pageSize, CancellationToken ct = default);

    Task<HandoverRequest?> GetCaseDetailAsync(int requestId, CancellationToken ct = default);

    Task<HandoverRequest?> GetCaseForInterventionAsync(int requestId, CancellationToken ct = default);

    Task<AdminStatsSnapshot> GetStatsAsync(CancellationToken ct = default);
}
