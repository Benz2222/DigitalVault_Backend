using DigitalVault.BLL.DTOs.Admin;

namespace DigitalVault.BLL.Interfaces;

public sealed record EffectiveHandoverPolicy(
    int ExecutorAcceptSlaDays,
    int ExecutorMaxActiveCases,
    int LegalMaxActiveCases,
    int CoolingOffHours);

public sealed record EffectiveProofOfLifePolicy(
    int DefaultFrequencyDays,
    int DefaultGracePeriodDays,
    int ReminderBeforeDays,
    int ReminderCooldownHours);

public interface IRuntimePolicyProvider
{
    Task<EffectiveHandoverPolicy> GetHandoverPolicyAsync(CancellationToken ct = default);

    Task<EffectiveProofOfLifePolicy> GetProofOfLifePolicyAsync(CancellationToken ct = default);

    Task<EncryptionPolicyDto> GetEncryptionPolicyAsync(CancellationToken ct = default);

    Task<DeadManSwitchPolicyDto> GetDeadManSwitchPolicyAsync(CancellationToken ct = default);
}
