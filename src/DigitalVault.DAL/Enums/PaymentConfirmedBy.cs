namespace DigitalVault.DAL.Enums;

/// <summary>Which path finalized a payment (member names are the strings stored in the database).</summary>
public enum PaymentConfirmedBy
{
    Ipn,
    Return,
    Admin,
}
