namespace DigitalVault.BLL.Configuration;

public sealed class HandoverOptions
{
    public const string SectionName = "Handover";

    public int ExecutorAcceptSlaDays { get; set; } = 7;

    public int ExecutorMaxActiveCases { get; set; } = 10;

    public int LegalMaxActiveCases { get; set; } = 10;

    public int CoolingOffHours { get; set; } = 0;

    public int JobPollingIntervalMinutes { get; set; } = 60;
}

public sealed class ProofOfLifeOptions
{
    public const string SectionName = "ProofOfLife";

    public int DefaultFrequencyDays { get; set; } = 90;

    public int DefaultGracePeriodDays { get; set; } = 30;

    public int ReminderBeforeDays { get; set; } = 7;

    public int ReminderCooldownHours { get; set; } = 24;
}
