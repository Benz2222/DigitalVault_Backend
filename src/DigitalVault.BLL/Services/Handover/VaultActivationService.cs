using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Vaults;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Handover;

public sealed class VaultActivationService : IVaultActivationService
{
    private readonly IVaultRepository _vaults;
    private readonly IExecutorAssignmentRepository _assignments;
    private readonly IProofOfLifeRepository _proofOfLife;
    private readonly IExecutorSelectionService _selection;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly HandoverOptions _handoverOptions;
    private readonly ProofOfLifeOptions _polOptions;

    public VaultActivationService(
        IVaultRepository vaults,
        IExecutorAssignmentRepository assignments,
        IProofOfLifeRepository proofOfLife,
        IExecutorSelectionService selection,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IOptions<ProofOfLifeOptions> polOptions)
    {
        _vaults = vaults;
        _assignments = assignments;
        _proofOfLife = proofOfLife;
        _selection = selection;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _handoverOptions = handoverOptions.Value;
        _polOptions = polOptions.Value;
    }

    public async Task<VaultActivationResultDto> ActivateAsync(int vaultId, CancellationToken ct = default)
    {
        var actorId = _currentUser.UserId
            ?? throw new ForbiddenException("Authenticated user context is missing.");

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var vault = await _vaults.GetOwnedWithAssetsAndBeneficiariesAsync(vaultId, actorId, token)
                ?? throw new NotFoundException("The requested vault was not found.");

            if (vault.Status != VaultStatus.Draft)
            {
                throw new ConflictException(
                    "Only vaults in Draft status can be activated.",
                    "VAULT_INVALID_STATE");
            }

            var activeAssets = vault.DigitalAssets
                .Where(a => a.Status == AssetStatus.Active)
                .ToList();

            if (activeAssets.Count == 0)
            {
                throw new BusinessRuleException(
                    "A vault must have at least one active asset before activation.",
                    "VAULT_NO_ACTIVE_ASSETS");
            }

            foreach (var asset in activeAssets)
            {
                var activeAllocations = asset.BeneficiaryAssignments
                    .Where(ba => ba.Status == BeneficiaryAssignmentStatus.Active)
                    .ToList();

                var total = activeAllocations.Sum(ba => ba.Allocation);
                if (total != 100.00m)
                {
                    throw new BusinessRuleException(
                        $"Asset '{asset.AssetName}' must have total active beneficiary allocation equal to 100.00% (current: {total:0.00}%).",
                        "VAULT_INCOMPLETE_ALLOCATION");
                }

                if (activeAllocations.Any(ba => ba.Beneficiary.Status != UserStatus.Active))
                {
                    throw new BusinessRuleException(
                        "All beneficiaries assigned to active assets must have active accounts before vault activation.",
                        "BENEFICIARY_NOT_ACTIVE");
                }
            }

            var emails = new List<EmailMessage>();
            var openAssignment = await _assignments.GetOpenByVaultAsync(vaultId, token);
            if (openAssignment is not null)
            {
                var snapshot = await _assignments.GetCandidateSnapshotAsync(
                    openAssignment.ExecutorId, vaultId, now, token);
                var adjusted = snapshot is not null && snapshot.HasOpenAssignmentOnVault && snapshot.OpenAssignmentCount > 0
                    ? snapshot with { OpenAssignmentCount = snapshot.OpenAssignmentCount - 1 }
                    : snapshot;

                if (!ExecutorEligibilityRules.Evaluate(adjusted, _handoverOptions.ExecutorMaxActiveCases, now).IsEligible)
                {
                    openAssignment.Status = ExecutorAssignmentStatus.Replaced;
                    openAssignment.EndedAt = now;
                    openAssignment.EndReason = "Executor no longer eligible at vault activation.";
                    await _tx.SaveChangesAsync(token);
                    openAssignment = null;
                }
            }

            if (openAssignment is null)
            {
                var (assigned, selectionEmails) = await _selection.AssignRandomInTransactionAsync(
                    vaultId, "VaultActivated", actorId, token);
                openAssignment = assigned;
                emails.AddRange(selectionEmails);
            }

            vault.Status = VaultStatus.Active;
            vault.UpdatedAt = now;

            var existingPol = await _proofOfLife.GetByUserIdAsync(actorId, token);
            if (existingPol is null)
            {
                _proofOfLife.Add(new ProofOfLife
                {
                    UserId = actorId,
                    FrequencyDays = _polOptions.DefaultFrequencyDays,
                    GracePeriodDays = _polOptions.DefaultGracePeriodDays,
                    LastPingAt = now,
                    NextPingDue = now.AddDays(_polOptions.DefaultFrequencyDays),
                    Status = ProofOfLifeStatus.Active,
                    MissedCount = 0,
                });
            }

            _audit.Record(AuditActions.VaultActivated, actorId, AuditResults.Success, "Vault", vault.VaultId);

            _notifications.AddInApp(
                actorId,
                "VaultActivated",
                "Vault activated",
                $"Your vault '{vault.VaultName}' is now active.",
                "Vault",
                vault.VaultId);

            var dto = new VaultActivationResultDto(
                vault.VaultId,
                vault.VaultName,
                vault.Status.ToString(),
                now,
                openAssignment.ExecutorAssignmentId,
                openAssignment.ExecutorId,
                openAssignment.Status.ToString());

            return (Dto: dto, Emails: emails);
        }, IsolationLevel.Serializable, ct));

        foreach (var email in outcome.Emails)
        {
            _emailDispatcher.Enqueue(email);
        }

        return outcome.Dto;
    }
}
