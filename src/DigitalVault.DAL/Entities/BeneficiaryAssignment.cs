using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class BeneficiaryAssignment : IHasCreatedAt, IHasUpdatedAt, IHasConcurrencyStamp
{
    public int AssignmentId { get; set; }

    public int AssetId { get; set; }

    public int BeneficiaryId { get; set; }

    public decimal Allocation { get; set; }

    public BeneficiaryAssignmentStatus Status { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid ConcurrencyStamp { get; set; }

    public virtual DigitalAsset Asset { get; set; } = null!;

    public virtual User Beneficiary { get; set; } = null!;

    public virtual ICollection<HandoverCase> HandoverCases { get; set; } = new List<HandoverCase>();
}
