using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class HandoverDocument : IHasCreatedAt, IHasUpdatedAt
{
    public int HandoverDocumentId { get; set; }

    public int RequestId { get; set; }

    public required HandoverDocumentType DocumentType { get; set; }

    public HandoverDocumentStatus Status { get; set; }

    public string FileName { get; set; } = null!;

    public string FileType { get; set; } = null!;

    public string StoragePath { get; set; } = null!;

    public bool IsEncrypted { get; set; } = true;

    public string Sha256 { get; set; } = null!;

    public long SizeBytes { get; set; }

    public int ReviewRound { get; set; }

    public int UploadedBy { get; set; }

    public bool? LastVerifiedValid { get; set; }

    public string? LastVerifiedSigner { get; set; }

    public string? LastVerifiedAlgorithm { get; set; }

    public DateTime? LastVerifiedAt { get; set; }

    public string? LastVerifiedProvider { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ICollection<Message> Messages { get; set; } = new List<Message>();

    public virtual HandoverRequest Request { get; set; } = null!;

    public virtual User UploadedByNavigation { get; set; } = null!;
}
