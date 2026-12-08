namespace DigitalVault.BLL.Services.Payments;

public static class PlanNames
{
    public const string Free = "Free";
}

public static class PaymentMethods
{
    public const string VnPay = "VNPay";
}

/// <summary>Limits used when the Free plan row is missing from the database (it is seeded by the migration).</summary>
public static class FreePlanDefaults
{
    public const int MaxVaults = 1;
    public const long MaxStorageBytes = 50L * 1024 * 1024;
}
