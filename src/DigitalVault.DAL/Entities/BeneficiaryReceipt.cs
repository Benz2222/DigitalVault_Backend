using System;
using System.Collections.Generic;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class BeneficiaryReceipt : IAppendOnly
{
    public int ReceiptId { get; set; }

    public int HandoverId { get; set; }

    public int BeneficiaryId { get; set; }

    public BeneficiaryReceiptStatus Status { get; set; }

    public string? ConfirmationNote { get; set; }

    public DateTime ConfirmedAt { get; set; }

    public virtual User Beneficiary { get; set; } = null!;

    public virtual HandoverCase Handover { get; set; } = null!;
}
