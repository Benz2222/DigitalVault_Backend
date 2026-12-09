using System;
using System.Collections.Generic;

namespace DigitalVault.DAL.Entities;

public partial class AuditLog : IAppendOnly
{
    public long LogId { get; set; }

    public int? UserId { get; set; }

    public string Action { get; set; } = null!;

    public string? EntityType { get; set; }

    public int? EntityId { get; set; }

    public DateTime Timestamp { get; set; }

    public string? Ipaddress { get; set; }

    public string Result { get; set; } = null!;

    /// <summary>Optional short human-readable context (for example an Admin's reason). Never put secrets here.</summary>
    public string? Details { get; set; }

    public virtual User? User { get; set; }
}
