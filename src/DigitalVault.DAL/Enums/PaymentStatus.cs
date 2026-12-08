namespace DigitalVault.DAL.Enums;

/// <summary>Status of a payment transaction (member names are the strings stored in the database).</summary>
public enum PaymentStatus
{
    Pending,
    Success,
    Failed,
}
