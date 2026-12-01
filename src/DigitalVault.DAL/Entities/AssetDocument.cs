using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class AssetDocument
{
    public int DocumentId { get; set; }

    public int AssetId { get; set; }

    public string FileName { get; set; } = null!;

    public required AssetDocumentType DocumentType { get; set; }

    public string FileType { get; set; } = null!;

    public string StoragePath { get; set; } = null!;

    public bool IsEncrypted { get; set; } = true;

    public string Sha256 { get; set; } = null!;

    public long SizeBytes { get; set; }

    public int UploadedBy { get; set; }

    public AssetDocumentStatus Status { get; set; }

    public DateTime UploadedAt { get; set; }

    public virtual DigitalAsset Asset { get; set; } = null!;

    public virtual User UploadedByNavigation { get; set; } = null!;
}
