namespace DigitalVault.DAL.Enums;

/// <summary>
/// Status of a user's subscription row. Expiry is evaluated on read (<c>Active</c> and <c>EndDate &gt; now</c>),
/// so no background job has to flip the status. <c>Expired</c> is also used when a plan is replaced by another one;
/// <c>Cancelled</c> is set by an Admin.
/// </summary>
public enum UserSubscriptionStatus
{
    Active,
    Expired,
    Cancelled,
}
