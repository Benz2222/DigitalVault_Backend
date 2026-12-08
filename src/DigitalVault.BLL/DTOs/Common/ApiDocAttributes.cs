using DigitalVault.BLL.Common;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Vaults;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.DTOs.Common;

/// <summary>
/// Documentation only (OpenAPI): the fixed set of values a string field can hold. The API reads it to emit <c>enum</c>;
/// it never validates anything. Sets are resolved from the real enums/rules, so they cannot drift from the code.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.Field)]
public sealed class ApiValuesAttribute : Attribute
{
    public ApiValuesAttribute(string set) => Set = set;

    public string Set { get; }

    public IReadOnlyList<string> Values => ApiValueSets.Resolve(Set);
}

/// <summary>
/// Documentation only (OpenAPI): length limits and a note for a string field. Unlike DataAnnotations it does not
/// trigger model validation, so it cannot change API behaviour. <see cref="MinLength"/> 0 means "not documented".
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.Field)]
public sealed class ApiStringAttribute : Attribute
{
    public ApiStringAttribute(int maxLength) => MaxLength = maxLength;

    public int MaxLength { get; }

    public int MinLength { get; init; }

    public string? Description { get; init; }
}

/// <summary>Names of the value sets usable with <see cref="ApiValuesAttribute"/>.</summary>
public static class ApiValueSets
{
    public const string Roles = nameof(Roles);
    public const string TwoFactorMethods = nameof(TwoFactorMethods);
    public const string RegisterStatuses = nameof(RegisterStatuses);
    public const string VaultStatuses = nameof(VaultStatuses);
    public const string AssetCategories = nameof(AssetCategories);
    public const string DocumentTypes = nameof(DocumentTypes);
    public const string ProofOfLifeStatuses = nameof(ProofOfLifeStatuses);
    public const string ExecutorAssignmentMethods = nameof(ExecutorAssignmentMethods);
    public const string ExecutorAssignmentStatuses = nameof(ExecutorAssignmentStatuses);
    public const string HandoverRequestTypes = nameof(HandoverRequestTypes);
    public const string HandoverRequestStatuses = nameof(HandoverRequestStatuses);
    public const string PaymentStatuses = nameof(PaymentStatuses);

    public static IReadOnlyList<string> Resolve(string set) => set switch
    {
        Roles => RoleNames.All,
        TwoFactorMethods => Enum.GetNames<TwoFactorMethod>(),
        RegisterStatuses => [nameof(UserStatus.PendingVerification)], // the only status registration returns
        VaultStatuses => Enum.GetNames<VaultStatus>(),
        AssetCategories => AssetRules.Categories,
        DocumentTypes => Enum.GetNames<AssetDocumentType>(),
        ProofOfLifeStatuses => Enum.GetNames<ProofOfLifeStatus>(),
        ExecutorAssignmentMethods => Enum.GetNames<ExecutorAssignmentMethod>(),
        ExecutorAssignmentStatuses => Enum.GetNames<ExecutorAssignmentStatus>(),
        HandoverRequestTypes => Enum.GetNames<HandoverRequestType>(),
        HandoverRequestStatuses => Enum.GetNames<HandoverRequestStatus>(),
        PaymentStatuses => Enum.GetNames<PaymentStatus>(),
        _ => throw new ArgumentOutOfRangeException(nameof(set), set, "Unknown value set."),
    };
}
