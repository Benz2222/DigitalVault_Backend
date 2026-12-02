namespace DigitalVault.BLL.Common;

/// <summary>The only valid role names (there is no Staff role). They match the seeded ROLES rows.</summary>
public static class RoleNames
{
    public const string Admin = "Admin";
    public const string Owner = "Owner";
    public const string Executor = "Executor";
    public const string Beneficiary = "Beneficiary";
    public const string LegalVerifier = "LegalVerifier";

    public static IReadOnlyList<string> All { get; } = [Admin, Owner, Executor, Beneficiary, LegalVerifier];
}
