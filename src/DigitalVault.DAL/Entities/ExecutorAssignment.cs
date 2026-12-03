using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class ExecutorAssignment : IHasConcurrencyStamp
{
    public int ExecutorAssignmentId { get; set; }

    public int VaultId { get; set; }

    public int ExecutorId { get; set; }

    public ExecutorAssignmentStatus Status { get; set; }

    public required ExecutorAssignmentMethod AssignmentMethod { get; set; }

    public int? CandidatePoolSize { get; set; }

    /// <summary>User who nominated/reassigned; null means the system.</summary>
    public int? AssignedByUserId { get; set; }

    public DateTime AssignedAt { get; set; }

    public DateTime? AcceptDeadline { get; set; }

    public DateTime? RespondedAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public string? EndReason { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User? AssignedByUser { get; set; }

    public virtual User Executor { get; set; } = null!;

    public virtual Vault Vault { get; set; } = null!;
}
