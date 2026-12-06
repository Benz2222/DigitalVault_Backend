using System;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class ProfessionalProfile : IHasCreatedAt, IHasUpdatedAt
{
    public int UserId { get; set; }

    public required ProfessionalType ProfessionType { get; set; }

    public int MaxActiveCases { get; set; }

    public bool IsAcceptingCases { get; set; }

    public string? LicenseNumber { get; set; }

    public string? Organization { get; set; }

    public DateTime? VerifiedAt { get; set; }

    public int? VerifiedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual User User { get; set; } = null!;

    public virtual User? VerifiedByNavigation { get; set; }
}
