using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class HandoverRequest : IHasConcurrencyStamp
{
    public int RequestId { get; set; }

    public int VaultId { get; set; }

    public int ExecutorId { get; set; }

    public required HandoverRequestType RequestType { get; set; }

    public HandoverRequestStatus Status { get; set; }

    public DateTime InitiatedAt { get; set; }

    public DateTime? SubmittedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual ICollection<Conversation> Conversations { get; set; } = new List<Conversation>();

    public virtual User Executor { get; set; } = null!;

    public virtual ICollection<HandoverCase> HandoverCases { get; set; } = new List<HandoverCase>();

    public virtual ICollection<HandoverDocument> HandoverDocuments { get; set; } = new List<HandoverDocument>();

    public virtual ICollection<LegalVerification> LegalVerifications { get; set; } = new List<LegalVerification>();

    public virtual Vault Vault { get; set; } = null!;
}
