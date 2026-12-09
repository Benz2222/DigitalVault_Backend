namespace DigitalVault.DAL.Enums;

/// <summary>How a subscription row came to exist (member names are the strings stored in the database).</summary>
public enum SubscriptionSource
{
    Payment,
    AdminGrant,
}
