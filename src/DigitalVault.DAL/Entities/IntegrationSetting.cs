using System;

namespace DigitalVault.DAL.Entities;

public partial class IntegrationSetting : IHasCreatedAt, IHasUpdatedAt
{
    public string Code { get; set; } = null!;

    public string DisplayName { get; set; } = null!;

    public string Provider { get; set; } = null!;

    public bool IsEnabled { get; set; }

    public DateTime? LastCheckedAt { get; set; }

    public string? LastCheckStatus { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
