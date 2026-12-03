using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Configuration;

public sealed class StorageOptionsValidator : IValidateOptions<StorageOptions>
{
    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.RootPath))
        {
            errors.Add("Storage:RootPath is required.");
        }

        if (options.MaxFileSizeBytes is < 1 or > 100L * 1024 * 1024)
        {
            errors.Add("Storage:MaxFileSizeBytes must be between 1 and 104857600 bytes.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public sealed class HandoverOptionsValidator : IValidateOptions<HandoverOptions>
{
    public ValidateOptionsResult Validate(string? name, HandoverOptions options)
    {
        var errors = new List<string>();
        if (options.ExecutorAcceptSlaDays is < 1 or > 90)
        {
            errors.Add("Handover:ExecutorAcceptSlaDays must be between 1 and 90.");
        }

        if (options.ExecutorMaxActiveCases is < 1 or > 100)
        {
            errors.Add("Handover:ExecutorMaxActiveCases must be between 1 and 100.");
        }

        if (options.LegalMaxActiveCases is < 1 or > 100)
        {
            errors.Add("Handover:LegalMaxActiveCases must be between 1 and 100.");
        }

        if (options.CoolingOffHours is < 0 or > 720)
        {
            errors.Add("Handover:CoolingOffHours must be between 0 and 720.");
        }

        if (options.JobPollingIntervalMinutes is < 1 or > 1440)
        {
            errors.Add("Handover:JobPollingIntervalMinutes must be between 1 and 1440.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public sealed class ProofOfLifeOptionsValidator : IValidateOptions<ProofOfLifeOptions>
{
    public ValidateOptionsResult Validate(string? name, ProofOfLifeOptions options)
    {
        var errors = new List<string>();
        if (options.DefaultFrequencyDays is < 1 or > 365)
        {
            errors.Add("ProofOfLife:DefaultFrequencyDays must be between 1 and 365.");
        }

        if (options.DefaultGracePeriodDays is < 1 or > 365)
        {
            errors.Add("ProofOfLife:DefaultGracePeriodDays must be between 1 and 365.");
        }

        if (options.ReminderBeforeDays is < 0 or > 90)
        {
            errors.Add("ProofOfLife:ReminderBeforeDays must be between 0 and 90.");
        }

        if (options.ReminderCooldownHours is < 1 or > 168)
        {
            errors.Add("ProofOfLife:ReminderCooldownHours must be between 1 and 168.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
