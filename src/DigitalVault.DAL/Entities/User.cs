using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class User : IHasCreatedAt, IHasUpdatedAt
{
    public int UserId { get; set; }

    public string FullName { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string? Phone { get; set; }

    public UserStatus Status { get; set; }

    /// <summary>Rotated whenever existing access tokens must stop working (password/role change, lock). Embedded in the JWT as <c>sstamp</c>.</summary>
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ICollection<AssetDocument> AssetDocuments { get; set; } = new List<AssetDocument>();

    public virtual Authentication? Authentication { get; set; }

    public virtual ProofOfLife? ProofOfLife { get; set; }

    public virtual ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();

    public virtual ICollection<BeneficiaryAssignment> BeneficiaryAssignments { get; set; } = new List<BeneficiaryAssignment>();

    public virtual ICollection<BeneficiaryReceipt> BeneficiaryReceipts { get; set; } = new List<BeneficiaryReceipt>();

    public virtual ICollection<DigitalSignature> DigitalSignatures { get; set; } = new List<DigitalSignature>();

    public virtual ICollection<Vault> DigitalVaults { get; set; } = new List<Vault>();

    public virtual ICollection<ExecutorAssignment> ExecutorAssignments { get; set; } = new List<ExecutorAssignment>();

    public virtual ICollection<HandoverDocument> HandoverDocuments { get; set; } = new List<HandoverDocument>();

    public virtual ICollection<HandoverRequest> HandoverRequests { get; set; } = new List<HandoverRequest>();

    public virtual ICollection<LegalVerification> LegalVerifications { get; set; } = new List<LegalVerification>();

    public virtual ICollection<Message> Messages { get; set; } = new List<Message>();

    public virtual ICollection<Notification> Notifications { get; set; } = new List<Notification>();

    public virtual ICollection<PaymentTransaction> PaymentTransactions { get; set; } = new List<PaymentTransaction>();

    public virtual ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();

    public virtual ICollection<SigningKey> SigningKeys { get; set; } = new List<SigningKey>();

    public virtual ICollection<TwoFactorAuth> TwoFactorAuths { get; set; } = new List<TwoFactorAuth>();

    public virtual ICollection<UserSubscription> UserSubscriptions { get; set; } = new List<UserSubscription>();

    public virtual ProfessionalProfile? ProfessionalProfile { get; set; }

    public virtual ICollection<Role> Roles { get; set; } = new List<Role>();
}
