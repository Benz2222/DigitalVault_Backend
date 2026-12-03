namespace DigitalVault.BLL.DTOs.Beneficiary;

public sealed record ConfirmReceiptRequest(string? Note);

public sealed record BeneficiaryReceiptDto(
    int ReceiptId,
    int GrantId,
    int RequestId,
    int AssetId,
    string AssetName,
    string GrantStatus,
    string RequestStatus,
    bool RequestAutoCompleted,
    string? Note,
    DateTime ConfirmedAt);
