namespace DigitalVault.BLL.DTOs.Owner;

public sealed record RequestStepUpResponse(DateTime ExpiresAt);

public sealed record HaltCaseRequest(string Reason, string OtpCode);

public sealed record HaltCaseResultDto(
    int CaseId,
    string CaseNumber,
    string Status,
    int VaultId,
    string VaultStatus,
    DateTime HaltedAt,
    string Reason);
