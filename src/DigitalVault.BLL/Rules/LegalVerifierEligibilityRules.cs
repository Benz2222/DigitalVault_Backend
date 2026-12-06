using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;

namespace DigitalVault.BLL.Rules;

public static class LegalVerifierEligibilityRules
{
    public const string NotEligibleCode = "LEGAL_VERIFIER_NOT_ELIGIBLE";

    public static EligibilityEvaluation Evaluate(VerifierCandidateSnapshot? candidate, int maxActiveCases, DateTime now)
    {
        if (candidate is null)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected legal verifier account was not found.");
        }

        if (!candidate.HasLegalVerifierRole)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected user does not have the LegalVerifier role.");
        }

        if (candidate.Status != UserStatus.Active)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected legal verifier account is not active.");
        }

        if (candidate.LockedUntil is not null && candidate.LockedUntil > now)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected legal verifier account is currently locked.");
        }

        if (candidate.IsVaultParticipant)
        {
            return EligibilityEvaluation.Ineligible(
                NotEligibleCode,
                "A user who is owner, beneficiary, or executor of the vault cannot verify its handover.");
        }

        if (!candidate.IsAcceptingCases)
        {
            return EligibilityEvaluation.Ineligible(NotEligibleCode, "The selected legal verifier is not accepting new cases.");
        }

        var capacity = candidate.ProfileMaxActiveCases ?? maxActiveCases;
        if (candidate.PendingVerificationCount >= capacity)
        {
            return EligibilityEvaluation.Ineligible(
                NotEligibleCode,
                "The selected legal verifier has reached the maximum number of pending verifications.");
        }

        return EligibilityEvaluation.Eligible;
    }

    public static void EnsureEligible(VerifierCandidateSnapshot? candidate, int maxActiveCases, DateTime now)
    {
        var result = Evaluate(candidate, maxActiveCases, now);
        if (!result.IsEligible)
        {
            throw new BusinessRuleException(result.FailureReason!, result.FailureCode!);
        }
    }
}
