using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Entities;

public partial class HandoverStatusHistory : IAppendOnly
{
    public long HistoryId { get; set; }

    public int RequestId { get; set; }

    public HandoverRequestStatus? FromStatus { get; set; }

    public HandoverRequestStatus ToStatus { get; set; }

    public string Action { get; set; } = null!;

    public int? ActorUserId { get; set; }

    public string? ActorRole { get; set; }

    public string? Reason { get; set; }

    public DateTime OccurredAt { get; set; }

    public virtual HandoverRequest Request { get; set; } = null!;

    public virtual User? ActorUser { get; set; }
}
