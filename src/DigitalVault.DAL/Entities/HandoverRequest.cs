using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class HandoverRequest : IHasConcurrencyStamp
{
    public int RequestId { get; set; }

    public int VaultId { get; set; }

    public int? ExecutorId { get; set; }

    public string CaseNumber { get; set; } = null!;

    public int? OpenedByUserId { get; set; }

    public required HandoverRequestType RequestType { get; set; }

    public HandoverRequestStatus Status { get; set; }

    public DateTime InitiatedAt { get; set; }

    public DateTime? ExecutorAcceptDeadline { get; set; }

    public DateTime? SubmittedAt { get; set; }

    public DateTime? ReleasedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public string? DeclineReason { get; set; }

    public DateTime? DeclinedAt { get; set; }

    public string? CancelReason { get; set; }

    public DateTime? CancelledAt { get; set; }

    public int? CancelledByUserId { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual ICollection<Conversation> Conversations { get; set; } = new List<Conversation>();

    public virtual User? Executor { get; set; }

    public virtual User? OpenedByUser { get; set; }

    public virtual User? CancelledByUser { get; set; }

    public virtual ICollection<HandoverCase> HandoverCases { get; set; } = new List<HandoverCase>();

    public virtual ICollection<HandoverDocument> HandoverDocuments { get; set; } = new List<HandoverDocument>();

    public virtual ICollection<HandoverStatusHistory> StatusHistories { get; set; } = new List<HandoverStatusHistory>();

    public virtual ICollection<LegalVerification> LegalVerifications { get; set; } = new List<LegalVerification>();

    public virtual Vault Vault { get; set; } = null!;
}
