namespace DigitalVault.BLL.DTOs.Vaults;

public sealed record VaultActivationResultDto(
    int VaultId,
    string VaultName,
    string Status,
    DateTime ActivatedAt,
    int? ExecutorAssignmentId,
    int? AssignedExecutorId,
    string? ExecutorAssignmentStatus);
