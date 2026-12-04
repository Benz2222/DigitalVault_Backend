using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Owner;

namespace DigitalVault.BLL.Interfaces;

/// <summary>The signed-in Owner's proof of life (the owner is always the caller).</summary>
public interface IProofOfLifeService
{
    /// <summary>Defaults (90/30 days, null dates) when nothing was saved yet; never writes.</summary>
    Task<ProofOfLifeDto> GetAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ConflictException">HANDOVER_IN_PROGRESS when a handover is open on one of the Owner's vaults.</exception>
    Task<ProofOfLifeDto> ConfirmAsync(CancellationToken ct = default);

    Task<ProofOfLifeDto> UpdateSettingsAsync(UpdateProofOfLifeSettingsRequest request, CancellationToken ct = default);
}

public interface IActivityService
{
    /// <summary>The caller's own audit rows, newest first.</summary>
    Task<PagedResult<ActivityEntryDto>> GetMyActivityAsync(int page, int pageSize, CancellationToken ct = default);

    /// <summary>Who did or viewed what on the Owner's vault (404 when it is not theirs). <paramref name="from"/>/<paramref name="to"/> are inclusive.</summary>
    Task<PagedResult<AccessLogEntryDto>> GetVaultAccessLogAsync(int vaultId, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);
}

public interface IOwnerHandoverService
{
    Task<VaultExecutorDto> GetVaultExecutorAsync(int vaultId, CancellationToken ct = default);

    Task<PagedResult<OwnerHandoverCaseDto>> ListCasesAsync(int page, int pageSize, CancellationToken ct = default);
}

public interface IOwnerOverviewService
{
    Task<OwnerDashboardDto> GetDashboardAsync(CancellationToken ct = default);

    /// <summary>Reference checklist for the Owner's vault (404 when it is not theirs).</summary>
    Task<VaultReadinessDto> GetReadinessAsync(int vaultId, CancellationToken ct = default);
}
