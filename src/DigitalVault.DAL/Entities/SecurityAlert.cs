using System;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class SecurityAlert : IHasCreatedAt
{
    public long AlertId { get; set; }

    public string RuleCode { get; set; } = null!;

    public required SecurityAlertSeverity Severity { get; set; }

    public required SecurityAlertStatus Status { get; set; }

    public int? UserId { get; set; }

    public int? VaultId { get; set; }

    public string Details { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public int? ResolvedBy { get; set; }

    public DateTime? ResolvedAt { get; set; }

    public string? ResolutionNote { get; set; }

    public virtual User? User { get; set; }

    public virtual Vault? Vault { get; set; }

    public virtual User? ResolvedByNavigation { get; set; }
}
