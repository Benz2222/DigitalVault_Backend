using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class DigitalSignature : IAppendOnly
{
    public int SignatureId { get; set; }

    public int VerificationId { get; set; }

    public int SigningKeyId { get; set; }

    public int SignerId { get; set; }

    public SigningAlgorithm Algorithm { get; set; }

    public string SignedContentHash { get; set; } = null!;

    public string SignedPayload { get; set; } = null!;

    public string SignatureData { get; set; } = null!;

    public string? CertificateInfo { get; set; }

    public DigitalSignatureStatus Status { get; set; }

    public DateTime SignedAt { get; set; }

    public virtual User Signer { get; set; } = null!;

    public virtual SigningKey SigningKey { get; set; } = null!;

    public virtual LegalVerification Verification { get; set; } = null!;
}
