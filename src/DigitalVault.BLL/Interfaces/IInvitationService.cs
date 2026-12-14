using DigitalVault.BLL.DTOs.Invitations;

namespace DigitalVault.BLL.Interfaces;

public interface IInvitationService
{
    // ---- Owner (scoped to the caller's vault)
    Task<ExecutorInvitationDto> InviteExecutorAsync(int vaultId, InviteExecutorRequest request, CancellationToken ct = default);

    Task RevokeExecutorInvitationAsync(int vaultId, int invitationId, CancellationToken ct = default);

    // ---- Recipient
    /// <summary>Anonymous: shows an invitation to the landing page from the email token.</summary>
    Task<InvitationLookupDto> LookupAsync(LookupInvitationRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<MyInvitationDto>> ListMineAsync(CancellationToken ct = default);

    Task<AcceptInvitationResultDto> AcceptAsync(int invitationId, CancellationToken ct = default);

    Task<DeclineInvitationResultDto> DeclineAsync(int invitationId, CancellationToken ct = default);

    // ---- Job
    Task<int> ProcessExpiredAsync(CancellationToken ct = default);
}
