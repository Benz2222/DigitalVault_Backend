using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Rules;

public sealed record EligibilityEvaluation(bool IsEligible, string? FailureCode, string? FailureReason)
{
    public static EligibilityEvaluation Eligible { get; } = new(true, null, null);

    public static EligibilityEvaluation Ineligible(string code, string reason) => new(false, code, reason);
}

/// <summary>Which checks apply when evaluating an executor.</summary>
public enum EligibilityMode
{
    /// <summary>A professional is being chosen (random pool, nomination by id, admin reassign): every check applies.</summary>
    ChoosingProfessional,

    /// <summary>A nominated professional accepts a Pending assignment: no re-verification, but accepting/capacity still apply.</summary>
    AcceptingNomination,

    /// <summary>Re-check of someone who already holds an Active assignment (an invited executor has no profile): only account/relationship checks.</summary>
    ExistingHolder,
}

public static class ExecutorEligibilityRules
{
    public const string NotEligibleCode = "EXECUTOR_NOT_ELIGIBLE";

    public static EligibilityEvaluation Evaluate(
        ExecutorCandidateSnapshot? candidate, int maxActiveCases, DateTime now, EligibilityMode mode = EligibilityMode.ChoosingProfessional)
    {
        if (candidate is null)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected executor account was not found.");
        }

        if (!candidate.HasExecutorRole)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected user does not have the Executor role.");
        }

        if (candidate.Status != UserStatus.Active)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected executor account is not active.");
        }

        if (candidate.LockedUntil is not null && candidate.LockedUntil > now)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected executor account is currently locked.");
        }

        if (candidate.IsVaultOwner)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The vault owner cannot be assigned as executor of their own vault.");
        }

        if (candidate.IsVaultBeneficiary)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "A beneficiary of the vault cannot be assigned as its executor.");
        }

        if (mode == EligibilityMode.ChoosingProfessional && !candidate.IsVerifiedProfessional)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected user is not a verified executor professional.");
        }

        if (mode == EligibilityMode.ChoosingProfessional && candidate.HasEndedAssignmentOnVault)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "This executor previously declined, was revoked, or was replaced for this vault.");
        }

        if (mode == EligibilityMode.ExistingHolder)
        {
            return EligibilityEvaluation.Eligible;
        }

        if (!candidate.IsAcceptingCases)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected executor is not accepting new cases.");
        }

        var capacity = candidate.ProfileMaxActiveCases ?? maxActiveCases;
        if (candidate.OpenAssignmentCount >= capacity)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected executor has reached the maximum number of active cases.");
        }

        return EligibilityEvaluation.Eligible;
    }

    public static void EnsureEligible(
        ExecutorCandidateSnapshot? candidate, int maxActiveCases, DateTime now, EligibilityMode mode = EligibilityMode.ChoosingProfessional)
    {
        var result = Evaluate(candidate, maxActiveCases, now, mode);
        if (!result.IsEligible)
        {
            throw new BusinessRuleException(result.FailureReason!, result.FailureCode!);
        }
    }
}
