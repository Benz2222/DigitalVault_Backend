using System;

namespace DigitalVault.DAL.Entities;

public partial class SystemSetting : IHasCreatedAt, IHasUpdatedAt
{
    public string Key { get; set; } = null!;

    public string Value { get; set; } = null!;

    public int? UpdatedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual User? UpdatedByNavigation { get; set; }
}
