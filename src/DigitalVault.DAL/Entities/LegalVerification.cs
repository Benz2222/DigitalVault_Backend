using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class LegalVerification : IHasConcurrencyStamp
{
    public int VerificationId { get; set; }

    public int RequestId { get; set; }

    public int VerifierId { get; set; }

    public int Round { get; set; }

    public LegalVerificationStatus Status { get; set; }

    public string? SubmissionNote { get; set; }

    public string? Comment { get; set; }

    public required VerifierAssignmentMethod AssignmentMethod { get; set; }

    public int? CandidatePoolSize { get; set; }

    /// <summary>Admin who reassigned; null means the system.</summary>
    public int? AssignedByUserId { get; set; }

    public DateTime SubmittedAt { get; set; }

    public DateTime? ReviewedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual User? AssignedByUser { get; set; }

    public virtual ICollection<DigitalSignature> DigitalSignatures { get; set; } = new List<DigitalSignature>();

    public virtual HandoverRequest Request { get; set; } = null!;

    public virtual User Verifier { get; set; } = null!;
}
