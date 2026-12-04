using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Step-up verification of a Beneficiary (email OTP). The caller is always the signed-in user.</summary>
public interface IBeneficiaryStepUpService
{
    /// <summary>Sends a code by email. A live code issued within the resend cooldown is reused (no new email).</summary>
    Task<StepUpChallengeDto> RequestAsync(CancellationToken ct = default);

    /// <exception cref="Exceptions.ValidationException">INVALID_OTP when the code is wrong, expired or used up.</exception>
    Task<StepUpVerifyResponse> VerifyAsync(StepUpVerifyRequest request, CancellationToken ct = default);

    /// <exception cref="Exceptions.ForbiddenException">STEP_UP_REQUIRED when there is no verification within the validity window.</exception>
    Task EnsureValidAsync(int userId, CancellationToken ct = default);
}

/// <summary>What the signed-in Beneficiary may see. Grants (HandoverCase In_Progress/Received) are the only door to asset data.</summary>
public interface IBeneficiaryAccessService
{
    /// <summary>Vaults the caller has an Active allocation in; no asset data and no step-up needed.</summary>
    Task<IReadOnlyList<DesignationDto>> GetDesignationsAsync(CancellationToken ct = default);

    /// <summary>Requires step-up.</summary>
    Task<PagedResult<InheritanceSummaryDto>> ListInheritancesAsync(int page, int pageSize, CancellationToken ct = default);

    /// <summary>Requires step-up. Decrypts the secret and audits the view in the same transaction (404 without a grant).</summary>
    Task<InheritanceDetailDto> GetInheritanceAsync(int grantId, CancellationToken ct = default);

    /// <summary>Requires step-up. Metadata of the Active documents of the granted asset.</summary>
    Task<IReadOnlyList<DocumentDto>> ListDocumentsAsync(int grantId, CancellationToken ct = default);

    /// <summary>Requires step-up. Decrypts and verifies the file; the audit entry is committed before the bytes are returned.</summary>
    Task<DocumentContentDto> DownloadDocumentAsync(int grantId, int documentId, CancellationToken ct = default);
}

public interface INotificationQueryService
{
    Task<PagedResult<NotificationDto>> ListAsync(bool? isRead, int page, int pageSize, CancellationToken ct = default);

    Task<UnreadCountDto> GetUnreadCountAsync(CancellationToken ct = default);

    /// <summary>404 when the notification is not the caller's. Marking an already read one is a no-op.</summary>
    Task MarkReadAsync(int notificationId, CancellationToken ct = default);

    Task MarkAllReadAsync(CancellationToken ct = default);
}
