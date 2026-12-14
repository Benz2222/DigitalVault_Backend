using System.Text.RegularExpressions;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Internal;

namespace DigitalVault.Tests.Model;

/// <summary>M1-M7 and M9: metadata of the finalized EF model (no database). Spec: docs/database/foundation-model-changes.md.</summary>
public sealed class FoundationModelTests
{
    private static IEnumerable<IEntityType> Entities => ModelFixture.DalEntities;

    private static string Table(IEntityType e) => e.GetTableName()!;

    private static string Col(IProperty p) => p.GetColumnName();

    private static string[] Cols(IEnumerable<IProperty> props) => props.Select(Col).ToArray();

    private static HashSet<string> QuotedValues(string sql) =>
        Regex.Matches(sql, "'([^']*)'").Select(m => m.Groups[1].Value).ToHashSet();

    // ---------------- M1 delete behaviour ----------------

    [Fact]
    public void M1_OnlyTechnicalCascadesExist_AllOtherForeignKeysRestrict_SelfFkNoAction()
    {
        var cascades = new HashSet<string>();
        foreach (var entity in Entities)
        {
            foreach (var fk in entity.GetForeignKeys())
            {
                var edge = $"{Table(fk.DeclaringEntityType)}->{Table(fk.PrincipalEntityType)}({string.Join(",", Cols(fk.Properties))})";
                if (fk.DeleteBehavior == DeleteBehavior.Cascade)
                {
                    cascades.Add(edge);
                }
                else if (fk.DeclaringEntityType == fk.PrincipalEntityType)
                {
                    Assert.True(DeleteBehavior.NoAction == fk.DeleteBehavior, $"self FK {edge} must be NoAction but is {fk.DeleteBehavior}");
                }
                else
                {
                    Assert.True(DeleteBehavior.Restrict == fk.DeleteBehavior, $"FK {edge} must be Restrict but is {fk.DeleteBehavior}");
                }
            }
        }

        Assert.Equal(
            new[]
            {
                "AUTHENTICATIONS->USERS(UserId)",
                "TWO_FACTOR_AUTHS->USERS(UserId)",
                "REFRESH_TOKENS->USERS(UserId)",
                "OTP_CHALLENGES->USERS(UserId)",
                "LOGIN_CHALLENGES->USERS(UserId)",
                "TWO_FACTOR_RECOVERY_CODES->USERS(UserId)",
                "EXTERNAL_LOGINS->USERS(UserId)",
                "USER_ROLES->USERS(UserId)",
            }.OrderBy(x => x),
            cascades.OrderBy(x => x));
    }

    [Fact]
    public void M1_RefreshTokenSelfForeignKeyIsNoAction()
    {
        var rt = ModelFixture.ByTable("REFRESH_TOKENS");
        var self = Assert.Single(rt.GetForeignKeys(), fk => fk.PrincipalEntityType == rt);
        Assert.Equal(DeleteBehavior.NoAction, self.DeleteBehavior);
        Assert.Equal(["ReplacedByTokenId"], Cols(self.Properties));
    }

    [Fact]
    public void M1_AuditLogUserForeignKeyIsRestrict_NotSetNull()
    {
        var fk = Assert.Single(ModelFixture.ByTable("AUDIT_LOGS").GetForeignKeys());
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
    }

    // ---------------- M2 concurrency stamps ----------------

    private static readonly string[] StampTables =
    [
        "DIGITAL_VAULTS", "DIGITAL_ASSETS", "BENEFICIARY_ASSIGNMENTS", "EXECUTOR_ASSIGNMENTS", "HANDOVER_REQUESTS",
        "HANDOVER_CASES", "LEGAL_VERIFICATIONS", "AUTHENTICATIONS", "TWO_FACTOR_AUTHS", "PROOF_OF_LIFE", "REFRESH_TOKENS", "OTP_CHALLENGES",
        "LOGIN_CHALLENGES", "TWO_FACTOR_RECOVERY_CODES", "SIGNING_KEYS", "PAYMENT_TRANSACTIONS", "USER_SUBSCRIPTIONS", "INVITATIONS",
    ];

    [Fact]
    public void M2_ConcurrencyStampExistsOnExactlyTheEighteenTables()
    {
        var withStamp = Entities.Where(e => typeof(IHasConcurrencyStamp).IsAssignableFrom(e.ClrType)).Select(Table);
        Assert.Equal(StampTables.OrderBy(x => x), withStamp.OrderBy(x => x));
        Assert.Equal(18, StampTables.Length);
    }

    [Fact]
    public void M2_StampIsRequiredGuidConcurrencyToken_NeverGenerated_AndIsTheOnlyToken()
    {
        foreach (var table in StampTables)
        {
            var p = ModelFixture.ByTable(table).FindProperty(nameof(IHasConcurrencyStamp.ConcurrencyStamp));
            Assert.NotNull(p);
            Assert.Equal(typeof(Guid), p!.ClrType);
            Assert.True(p.IsConcurrencyToken, table);
            Assert.False(p.IsNullable, table);
            Assert.Equal(ValueGenerated.Never, p.ValueGenerated);
        }

        var tokens = Entities.SelectMany(e => e.GetProperties().Where(p => p.IsConcurrencyToken).Select(p => $"{Table(e)}.{p.Name}"));
        Assert.Equal(StampTables.Select(t => $"{t}.ConcurrencyStamp").OrderBy(x => x), tokens.OrderBy(x => x));
    }

    [Fact]
    public void M2_TimestampInterfacesMatchSpec()
    {
        string[] createdAndUpdated =
        [
            "USERS", "AUTHENTICATIONS", "TWO_FACTOR_AUTHS", "DIGITAL_VAULTS", "DIGITAL_ASSETS", "BENEFICIARY_ASSIGNMENTS",
            "HANDOVER_DOCUMENTS", "PROOF_OF_LIFE", "CONVERSATIONS", "PROFESSIONAL_PROFILES", "SYSTEM_SETTINGS", "INTEGRATION_SETTINGS", "PAYMENT_TRANSACTIONS",
            "SUBSCRIPTION_PLANS",
        ];
        string[] createdOnly = ["ENCRYPTION_KEYS", "NOTIFICATIONS", "USER_SUBSCRIPTIONS", "REFRESH_TOKENS", "OTP_CHALLENGES",
            "LOGIN_CHALLENGES", "TWO_FACTOR_RECOVERY_CODES", "EXTERNAL_LOGINS", "SIGNING_KEYS", "STORED_FILES", "SECURITY_ALERTS", "INVITATIONS"];

        Assert.Equal(
            createdAndUpdated.Concat(createdOnly).OrderBy(x => x),
            Entities.Where(e => typeof(IHasCreatedAt).IsAssignableFrom(e.ClrType)).Select(Table).OrderBy(x => x));
        Assert.Equal(
            createdAndUpdated.OrderBy(x => x),
            Entities.Where(e => typeof(IHasUpdatedAt).IsAssignableFrom(e.ClrType)).Select(Table).OrderBy(x => x));
        Assert.Equal(
            new[] { "AUDIT_LOGS", "BENEFICIARY_RECEIPTS", "DIGITAL_SIGNATURES", "HANDOVER_STATUS_HISTORY", "STORED_FILES" }.OrderBy(x => x),
            Entities.Where(e => typeof(IAppendOnly).IsAssignableFrom(e.ClrType)).Select(Table).OrderBy(x => x));
    }

    // ---------------- M3 no DB defaults ----------------

    [Fact]
    public void M3_NoPropertyHasDefaultValueOrDefaultSqlOrComputedColumn()
    {
        var offenders = new List<string>();
        foreach (var e in Entities)
        {
            foreach (var p in e.GetProperties())
            {
                var name = $"{Table(e)}.{Col(p)}";
                if (p.GetDefaultValueSql() is not null) offenders.Add($"{name} defaultSql={p.GetDefaultValueSql()}");
                if (p.FindAnnotation(RelationalAnnotationNames.DefaultValue) is not null) offenders.Add($"{name} HasDefaultValue");
                if (p.GetComputedColumnSql() is not null) offenders.Add($"{name} computed");
            }
        }

        Assert.True(offenders.Count == 0, string.Join("; ", offenders));
    }

    [Fact]
    public void M3_NoSysdatetimeAnywhereInCheckConstraintsOrFilters()
    {
        foreach (var e in Entities)
        {
            foreach (var c in e.GetCheckConstraints())
            {
                Assert.DoesNotContain("sysdatetime", c.Sql, StringComparison.OrdinalIgnoreCase);
            }

            foreach (var i in e.GetIndexes())
            {
                Assert.DoesNotContain("sysdatetime", i.GetFilter() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void M3_EntityInitializers_IsEncryptedDefaultsTrue_ForDocuments()
    {
        Assert.True(new AssetDocument { DocumentType = AssetDocumentType.Other }.IsEncrypted);
        Assert.True(new HandoverDocument { DocumentType = HandoverDocumentType.SupportingEvidence }.IsEncrypted);
    }

    [Fact]
    public void M3_ProofOfLifeHasNoFrequencyDefaults()
    {
        var e = ModelFixture.ByTable("PROOF_OF_LIFE");
        Assert.Null(e.FindProperty("FrequencyDays")!.FindAnnotation(RelationalAnnotationNames.DefaultValue));
        Assert.Null(e.FindProperty("GracePeriodDays")!.FindAnnotation(RelationalAnnotationNames.DefaultValue));
        Assert.Equal(0, new ProofOfLife().FrequencyDays);
    }

    // ---------------- M4 enums + CHECK constraints ----------------

    private sealed record EnumColumn(string Table, string Column, Type Enum, int Length);

    private static readonly EnumColumn[] EnumColumns =
    [
        new("USERS", "Status", typeof(UserStatus), 20),
        new("DIGITAL_VAULTS", "Status", typeof(VaultStatus), 20),
        new("DIGITAL_ASSETS", "Status", typeof(AssetStatus), 20),
        new("ASSET_DOCUMENTS", "Status", typeof(AssetDocumentStatus), 20),
        new("ASSET_DOCUMENTS", "DocumentType", typeof(AssetDocumentType), 30),
        new("BENEFICIARY_ASSIGNMENTS", "Status", typeof(BeneficiaryAssignmentStatus), 20),
        new("EXECUTOR_ASSIGNMENTS", "Status", typeof(ExecutorAssignmentStatus), 20),
        new("EXECUTOR_ASSIGNMENTS", "AssignmentMethod", typeof(ExecutorAssignmentMethod), 20),
        new("HANDOVER_REQUESTS", "Status", typeof(HandoverRequestStatus), 20),
        new("HANDOVER_REQUESTS", "RequestType", typeof(HandoverRequestType), 20),
        new("HANDOVER_CASES", "Status", typeof(HandoverCaseStatus), 20),
        new("HANDOVER_DOCUMENTS", "DocumentType", typeof(HandoverDocumentType), 30),
        new("HANDOVER_DOCUMENTS", "Status", typeof(HandoverDocumentStatus), 20),
        new("LEGAL_VERIFICATIONS", "Status", typeof(LegalVerificationStatus), 20),
        new("PROOF_OF_LIFE", "Status", typeof(ProofOfLifeStatus), 20),
        new("TWO_FACTOR_AUTHS", "Method", typeof(TwoFactorMethod), 20),
        new("REFRESH_TOKENS", "RevokedReason", typeof(RefreshTokenRevokedReason), 30),
        new("OTP_CHALLENGES", "Purpose", typeof(OtpPurpose), 30),
        new("LOGIN_CHALLENGES", "Method", typeof(TwoFactorMethod), 20),
        new("HANDOVER_STATUS_HISTORY", "FromStatus", typeof(HandoverRequestStatus), 20),
        new("HANDOVER_STATUS_HISTORY", "ToStatus", typeof(HandoverRequestStatus), 20),
        new("SIGNING_KEYS", "Algorithm", typeof(SigningAlgorithm), 30),
        new("SIGNING_KEYS", "Status", typeof(SigningKeyStatus), 20),
        new("DIGITAL_SIGNATURES", "Algorithm", typeof(SigningAlgorithm), 30),
        new("DIGITAL_SIGNATURES", "Status", typeof(DigitalSignatureStatus), 20),
        new("LEGAL_VERIFICATIONS", "AssignmentMethod", typeof(VerifierAssignmentMethod), 30),
        new("BENEFICIARY_RECEIPTS", "Status", typeof(BeneficiaryReceiptStatus), 20),
        new("CONVERSATIONS", "Type", typeof(ConversationType), 20),
        new("MESSAGES", "MessageType", typeof(MessageType), 20),
        new("PROFESSIONAL_PROFILES", "ProfessionType", typeof(ProfessionalType), 20),
        new("SECURITY_ALERTS", "Severity", typeof(SecurityAlertSeverity), 20),
        new("SECURITY_ALERTS", "Status", typeof(SecurityAlertStatus), 20),
        new("PAYMENT_TRANSACTIONS", "Status", typeof(PaymentStatus), 20),
        new("USER_SUBSCRIPTIONS", "Status", typeof(UserSubscriptionStatus), 20),
        new("USER_SUBSCRIPTIONS", "Source", typeof(SubscriptionSource), 20),
        new("PAYMENT_TRANSACTIONS", "ConfirmedBy", typeof(PaymentConfirmedBy), 20),
        new("INVITATIONS", "InvitationType", typeof(InvitationType), 20),
        new("INVITATIONS", "Status", typeof(InvitationStatus), 20),
    ];

    private static IProperty EnumProperty(EnumColumn c) =>
        ModelFixture.ByTable(c.Table).GetProperties().Single(p => Col(p) == c.Column);

    [Fact]
    public void M4_ThirtyEightEnumColumnsAreMapped_AndNoOtherPropertyIsAnEnum()
    {
        var actual = Entities
            .SelectMany(e => e.GetProperties().Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType).IsEnum)
                .Select(p => $"{Table(e)}.{Col(p)}"))
            .OrderBy(x => x);
        Assert.Equal(EnumColumns.Select(c => $"{c.Table}.{c.Column}").OrderBy(x => x), actual);
        Assert.Equal(38, EnumColumns.Length);
    }

    [Fact]
    public void M4_EnumColumnsUseStringConversion_WithCorrectLengthAndVarchar()
    {
        foreach (var c in EnumColumns)
        {
            var p = EnumProperty(c);
            Assert.Equal(c.Enum, Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType);
            Assert.Equal(typeof(string), p.GetProviderClrType() ?? p.GetValueConverter()?.ProviderClrType);
            Assert.Equal(c.Length, p.GetMaxLength());
            Assert.False(p.IsUnicode() ?? true, $"{c.Table}.{c.Column} must be non-unicode");
            var longest = Enum.GetNames(c.Enum).Max(n => n.Length);
            Assert.True(longest <= c.Length, $"{c.Enum.Name} longest member {longest} > {c.Length}");
        }
    }

    [Fact]
    public void M4_EveryEnumColumnHasCheckConstraint_ListingExactlyTheEnumNames()
    {
        foreach (var c in EnumColumns)
        {
            var entity = ModelFixture.ByTable(c.Table);
            var ck = Assert.Single(entity.GetCheckConstraints(), x => x.Name == $"CK_{c.Table}_{c.Column}");
            Assert.Contains(c.Column, ck.Sql);
            Assert.Equal(Enum.GetNames(c.Enum).ToHashSet(), QuotedValues(ck.Sql));
        }
    }

    [Fact]
    public void M4_EnumMemberNamesMatchSpec()
    {
        Assert.Equal(["Pending_Executor", "Draft", "Pending_Legal", "Additional_Info", "Approved", "In_Progress", "Completed", "Rejected", "Declined", "Cancelled"],
            Enum.GetNames<HandoverRequestStatus>());
        Assert.Equal(["Pending", "In_Progress", "Completed", "Received", "Cancelled"], Enum.GetNames<HandoverCaseStatus>());
        Assert.Equal(["Pending", "Approved", "Rejected", "Additional_Info"], Enum.GetNames<LegalVerificationStatus>());
        Assert.Equal(["Pending", "Active", "Declined", "Revoked", "Replaced", "Completed"], Enum.GetNames<ExecutorAssignmentStatus>());
        Assert.Equal(["OwnerNominated", "SystemRandom", "AdminReassigned"], Enum.GetNames<ExecutorAssignmentMethod>());
        Assert.Equal(["Manual", "ExecutorReport", "DeadManSwitch", "AdminOpened"], Enum.GetNames<HandoverRequestType>());
        Assert.Equal(["PendingVerification", "Active", "Locked", "Disabled"], Enum.GetNames<UserStatus>());
        Assert.Equal(["Draft", "Active", "UnderHandover", "Released", "Closed"], Enum.GetNames<VaultStatus>());
        Assert.Equal(["Active", "Revoked"], Enum.GetNames<AssetStatus>());
        Assert.Equal(["Active", "Revoked"], Enum.GetNames<AssetDocumentStatus>());
        Assert.Equal(["Will", "OwnershipProof", "Other"], Enum.GetNames<AssetDocumentType>());
        Assert.Equal(["Active", "Revoked"], Enum.GetNames<BeneficiaryAssignmentStatus>());
        Assert.Equal(["DeathCertificate", "SupportingEvidence", "AdditionalInformation", "CompletionReport"], Enum.GetNames<HandoverDocumentType>());
        Assert.Equal(["Active", "Superseded"], Enum.GetNames<HandoverDocumentStatus>());
        Assert.Equal(["Active", "Warning", "Triggered", "Paused"], Enum.GetNames<ProofOfLifeStatus>());
        Assert.Equal(["Email", "Totp"], Enum.GetNames<TwoFactorMethod>());
        Assert.Equal(["Rotated", "Logout", "ReuseDetected", "PasswordChanged", "AdminRevoked", "PasswordReset", "SessionRevoked", "TwoFactorChanged"],
            Enum.GetNames<RefreshTokenRevokedReason>());
        Assert.Equal(["EmailVerification", "LoginTwoFactor", "PasswordReset", "BeneficiaryStepUp", "AssetSecretStepUp", "TwoFactorSetup", "TwoFactorDisable", "SetPassword", "OwnerHaltStepUp"],
            Enum.GetNames<OtpPurpose>());
        Assert.Equal(["EcdsaP256Sha256", "RsaPssSha256"], Enum.GetNames<SigningAlgorithm>());
        Assert.Equal(["Active", "Rotated", "Revoked"], Enum.GetNames<SigningKeyStatus>());
        Assert.Equal(["Valid", "Revoked"], Enum.GetNames<DigitalSignatureStatus>());
        Assert.Equal(["SystemRandom", "PreviousRoundRetained", "AdminReassigned"], Enum.GetNames<VerifierAssignmentMethod>());
        Assert.Equal(["Confirmed"], Enum.GetNames<BeneficiaryReceiptStatus>());
        Assert.Equal(["HandoverReview"], Enum.GetNames<ConversationType>());
        Assert.Equal(["Text", "Attachment", "TextWithAttachment"], Enum.GetNames<MessageType>());
        Assert.Equal(["Executor", "LegalVerifier"], Enum.GetNames<ProfessionalType>());
        Assert.Equal(["Low", "Medium", "High", "Critical"], Enum.GetNames<SecurityAlertSeverity>());
        Assert.Equal(["Open", "Resolved"], Enum.GetNames<SecurityAlertStatus>());
    }

    [Fact]
    public void M4_NonEnumCheckConstraintsExistWithExpectedShape()
    {
        string Sql(string table, string name) =>
            Assert.Single(ModelFixture.ByTable(table).GetCheckConstraints(), c => c.Name == name).Sql;

        var alloc = Sql("BENEFICIARY_ASSIGNMENTS", "CK_BENEFICIARY_ASSIGNMENTS_Allocation");
        Assert.Contains("Allocation", alloc);
        Assert.Contains("100", alloc);
        Assert.Contains("0", alloc);

        Assert.Contains("SizeBytes", Sql("ASSET_DOCUMENTS", "CK_ASSET_DOCUMENTS_SizeBytes"));
        Assert.Contains("SizeBytes", Sql("HANDOVER_DOCUMENTS", "CK_HANDOVER_DOCUMENTS_SizeBytes"));
        Assert.Contains("ReviewRound", Sql("HANDOVER_DOCUMENTS", "CK_HANDOVER_DOCUMENTS_ReviewRound"));

        var totp = Sql("TWO_FACTOR_AUTHS", "CK_TWO_FACTOR_AUTHS_SecretEncrypted");
        Assert.Contains("SecretEncrypted", totp);
        Assert.Contains("Totp", totp);

        var pool = Sql("EXECUTOR_ASSIGNMENTS", "CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize");
        Assert.Contains("CandidatePoolSize", pool);
        Assert.Contains("SystemRandom", pool);

        var revoked = Sql("REFRESH_TOKENS", "CK_REFRESH_TOKENS_Revoked");
        Assert.Contains("RevokedAt", revoked);
        Assert.Contains("RevokedReason", revoked);

        Assert.Contains("KeyVersion", Sql("SIGNING_KEYS", "CK_SIGNING_KEYS_KeyVersion"));
        Assert.Contains("Round", Sql("LEGAL_VERIFICATIONS", "CK_LEGAL_VERIFICATIONS_Round"));

        var verifierPool = Sql("LEGAL_VERIFICATIONS", "CK_LEGAL_VERIFICATIONS_CandidatePoolSize");
        Assert.Contains("CandidatePoolSize", verifierPool);
        Assert.Contains("SystemRandom", verifierPool);

        var msgContent = Sql("MESSAGES", "CK_MESSAGES_ContentOrDocument");
        Assert.Contains("Content", msgContent);
        Assert.Contains("HandoverDocumentId", msgContent);
    }

    [Fact]
    public void M4_EveryCheckConstraintFollowsNamingConvention()
    {
        foreach (var e in Entities)
        {
            foreach (var c in e.GetCheckConstraints())
            {
                Assert.StartsWith($"CK_{Table(e)}_", c.Name);
            }
        }
    }

    [Fact]
    public void M4_CheckConstraintSqlDoesNotUseUnsafeConstructs()
    {
        foreach (var e in Entities)
        {
            foreach (var c in e.GetCheckConstraints())
            {
                Assert.DoesNotContain(";", c.Sql);
                Assert.DoesNotContain("--", c.Sql);
            }
        }
    }

    // ---------------- M5 unique indexes ----------------

    private sealed record Uq(string Table, string Name, string[] Columns, string? FilterNeedle = null);

    private static readonly Uq[] UniqueIndexes =
    [
        new("AUTHENTICATIONS", "UQ_AUTHENTICATIONS_UserId", ["UserId"]),
        new("TWO_FACTOR_AUTHS", "UQ_TWO_FACTOR_AUTHS_UserId_Method", ["UserId", "Method"]),
        new("REFRESH_TOKENS", "UQ_REFRESH_TOKENS_TokenHash", ["TokenHash"]),
        new("REFRESH_TOKENS", "UQ_REFRESH_TOKENS_ReplacedByTokenId", ["ReplacedByTokenId"], "IS NOT NULL"),
        new("ENCRYPTION_KEYS", "UQ_ENCRYPTION_KEYS_AssetId_KeyVersion", ["AssetId", "KeyVersion"]),
        new("HANDOVER_DOCUMENTS", "UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate", ["RequestId"], "DeathCertificate"),
        new("BENEFICIARY_ASSIGNMENTS", "UQ_BENEFICIARY_ASSIGNMENTS_AssetId_BeneficiaryId_Active", ["AssetId", "BeneficiaryId"], "Active"),
        new("EXECUTOR_ASSIGNMENTS", "UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open", ["VaultId"], "Pending"),
        new("HANDOVER_REQUESTS", "UQ_HANDOVER_REQUESTS_VaultId_Open", ["VaultId"], "Pending_Executor"),
        new("HANDOVER_CASES", "UQ_HANDOVER_CASES_RequestId_AssignmentId", ["RequestId", "AssignmentId"]),
        new("BENEFICIARY_RECEIPTS", "UQ_BENEFICIARY_RECEIPTS_HandoverId", ["HandoverId"]),
        new("PROOF_OF_LIFE", "UQ_PROOF_OF_LIFE_UserId", ["UserId"]),
        new("HANDOVER_REQUESTS", "UQ_HANDOVER_REQUESTS_CaseNumber", ["CaseNumber"]),
        new("SIGNING_KEYS", "UQ_SIGNING_KEYS_UserId_KeyVersion", ["UserId", "KeyVersion"]),
        new("SIGNING_KEYS", "UQ_SIGNING_KEYS_UserId_Active", ["UserId"], "Active"),
        new("SIGNING_KEYS", "UQ_SIGNING_KEYS_PublicKeyFingerprint", ["PublicKeyFingerprint"]),
        new("DIGITAL_SIGNATURES", "UQ_DIGITAL_SIGNATURES_VerificationId_Valid", ["VerificationId"], "Valid"),
        new("LEGAL_VERIFICATIONS", "UQ_LEGAL_VERIFICATIONS_RequestId_Round", ["RequestId", "Round"]),
        new("LEGAL_VERIFICATIONS", "UQ_LEGAL_VERIFICATIONS_RequestId_Pending", ["RequestId"], "Pending"),
        new("CONVERSATIONS", "UQ_CONVERSATIONS_RequestId", ["RequestId"], "IS NOT NULL"),
    ];

    [Fact]
    public void M5_AllSpecifiedUniqueIndexesExistWithCorrectColumnsAndFilters()
    {
        foreach (var u in UniqueIndexes)
        {
            var idx = Assert.Single(ModelFixture.ByTable(u.Table).GetIndexes(), i => i.GetDatabaseName() == u.Name);
            Assert.True(idx.IsUnique, u.Name);
            Assert.Equal(u.Columns, Cols(idx.Properties));
            if (u.FilterNeedle is null)
            {
                Assert.Null(idx.GetFilter());
            }
            else
            {
                Assert.Contains(u.FilterNeedle, idx.GetFilter());
            }
        }
    }

    [Fact]
    public void M5_FilteredIndexFiltersUseOnlySupportedOperatorsAndExactEnumSets()
    {
        string Filter(string t, string n) =>
            ModelFixture.ByTable(t).GetIndexes().Single(i => i.GetDatabaseName() == n).GetFilter()!;

        Assert.Equal(
            StatusSets.OpenExecutorAssignment.Select(x => x.ToString()).ToHashSet(),
            QuotedValues(Filter("EXECUTOR_ASSIGNMENTS", "UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open")));
        Assert.Equal(
            StatusSets.OpenHandoverRequest.Select(x => x.ToString()).ToHashSet(),
            QuotedValues(Filter("HANDOVER_REQUESTS", "UQ_HANDOVER_REQUESTS_VaultId_Open")));
        Assert.Equal(
            new HashSet<string> { "DeathCertificate", "Active" },
            QuotedValues(Filter("HANDOVER_DOCUMENTS", "UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate")));
        Assert.Equal(
            new HashSet<string> { "Active" },
            QuotedValues(Filter("BENEFICIARY_ASSIGNMENTS", "UQ_BENEFICIARY_ASSIGNMENTS_AssetId_BeneficiaryId_Active")));
        Assert.Equal(
            new HashSet<string> { "Active" },
            QuotedValues(Filter("SIGNING_KEYS", "UQ_SIGNING_KEYS_UserId_Active")));
        Assert.Equal(
            new HashSet<string> { "Valid" },
            QuotedValues(Filter("DIGITAL_SIGNATURES", "UQ_DIGITAL_SIGNATURES_VerificationId_Valid")));
        Assert.Equal(
            new HashSet<string> { "Pending" },
            QuotedValues(Filter("LEGAL_VERIFICATIONS", "UQ_LEGAL_VERIFICATIONS_RequestId_Pending")));

        foreach (var e in Entities)
        {
            foreach (var i in e.GetIndexes().Where(i => i.GetFilter() is not null))
            {
                // SQL Server filtered indexes forbid OR/NOT/functions: only IN, =, <>, IS [NOT] NULL joined by AND.
                var f = i.GetFilter()!;
                Assert.DoesNotMatch(@"\bOR\b|\bNOT IN\b|\bLIKE\b|\bBETWEEN\b|\(\s*SELECT\b", f.ToUpperInvariant());
            }
        }
    }

    [Fact]
    public void M5_UniqueIndexesThatReplacedPlainIndexesNoLongerExistAsNonUnique()
    {
        Assert.DoesNotContain(ModelFixture.ByTable("HANDOVER_CASES").GetIndexes(), i => i.GetDatabaseName() == "IX_HANDOVER_CASES_RequestId");
        Assert.DoesNotContain(ModelFixture.ByTable("BENEFICIARY_RECEIPTS").GetIndexes(), i => i.GetDatabaseName() == "IX_BENEFICIARY_RECEIPTS_HandoverId");
        Assert.DoesNotContain(ModelFixture.ByTable("ENCRYPTION_KEYS").GetIndexes(), i => i.GetDatabaseName() == "IX_ENCRYPTION_KEYS_AssetId");
        Assert.DoesNotContain(ModelFixture.ByTable("CONVERSATIONS").GetIndexes(), i => i.GetDatabaseName() == "IX_CONVERSATIONS_RequestId");
        Assert.DoesNotContain(ModelFixture.ByTable("MESSAGES").GetIndexes(), i => i.GetDatabaseName() == "IX_MESSAGES_ConversationId");
    }

    [Fact]
    public void M5_RefreshTokenFamilyIndexExistsNonUnique()
    {
        var idx = Assert.Single(ModelFixture.ByTable("REFRESH_TOKENS").GetIndexes(), i => i.GetDatabaseName() == "IX_REFRESH_TOKENS_FamilyId");
        Assert.False(idx.IsUnique);
        Assert.Equal(["FamilyId"], Cols(idx.Properties));
    }

    [Fact]
    public void M5_RefreshTokenHashIsFixedLengthAscii64()
    {
        var p = ModelFixture.ByTable("REFRESH_TOKENS").GetProperties().Single(x => Col(x) == "TokenHash");
        Assert.Equal(64, p.GetMaxLength());
        Assert.True(p.IsFixedLength());
        Assert.False(p.IsUnicode());
    }

    // ---------------- M6 dropped columns / renamed table ----------------

    [Fact]
    public void M6_RefreshTokensTableRenamedAndColumnsReplaced()
    {
        Assert.DoesNotContain(Entities, e => Table(e) == "RefreshTokens");
        var cols = Cols(ModelFixture.ByTable("REFRESH_TOKENS").GetProperties());
        foreach (var gone in new[] { "Token", "IsRevoked", "ReplacedByToken", "UpdatedAt" })
        {
            Assert.DoesNotContain(gone, cols);
        }

        foreach (var added in new[] { "TokenHash", "FamilyId", "RevokedAt", "RevokedReason", "ReplacedByTokenId", "ConcurrencyStamp" })
        {
            Assert.Contains(added, cols);
        }
    }

    [Fact]
    public void M6_UsersAndTwoFactorDroppedColumns_AndNewColumns()
    {
        Assert.DoesNotContain("IdentityNumber", Cols(ModelFixture.ByTable("USERS").GetProperties()));

        var tf = Cols(ModelFixture.ByTable("TWO_FACTOR_AUTHS").GetProperties());
        Assert.DoesNotContain("Secret", tf);
        Assert.Contains("SecretEncrypted", tf);
        Assert.Contains("LastUsedTimeStep", tf);
        var enc = ModelFixture.ByTable("TWO_FACTOR_AUTHS").GetProperties().Single(p => Col(p) == "SecretEncrypted");
        Assert.Equal(256, enc.GetMaxLength());
        Assert.True(enc.IsNullable);
    }

    [Fact]
    public void M6_UserNavigationsAreOneToOne()
    {
        var user = ModelFixture.ByTable("USERS");
        Assert.False(user.FindNavigation(nameof(User.Authentication))!.IsCollection);
        Assert.False(user.FindNavigation(nameof(User.ProofOfLife))!.IsCollection);
        Assert.Null(user.FindNavigation("Authentications"));
        Assert.Null(user.FindNavigation("ProofOfLives"));
    }

    [Fact]
    public void M6_NewEncryptedBlobAndDocumentColumns()
    {
        var vault = Cols(ModelFixture.ByTable("DIGITAL_VAULTS").GetProperties());
        Assert.Contains("HandoverInstructionsEncrypted", vault);
        var asset = Cols(ModelFixture.ByTable("DIGITAL_ASSETS").GetProperties());
        Assert.Contains("EncryptedPayload", asset);
        Assert.Contains("HandoverInstructionsEncrypted", asset);
        foreach (var t in new[] { "ASSET_DOCUMENTS", "HANDOVER_DOCUMENTS" })
        {
            var cols = ModelFixture.ByTable(t).GetProperties().ToList();
            var sha = cols.Single(p => Col(p) == "Sha256");
            Assert.Equal(64, sha.GetMaxLength());
            Assert.True(sha.IsFixedLength());
            Assert.Contains(cols, p => Col(p) == "SizeBytes" && p.ClrType == typeof(long));
        }

        var exec = Cols(ModelFixture.ByTable("EXECUTOR_ASSIGNMENTS").GetProperties());
        foreach (var c in new[] { "AssignmentMethod", "CandidatePoolSize", "AssignedByUserId", "RespondedAt", "EndedAt", "EndReason" })
        {
            Assert.Contains(c, exec);
        }

        Assert.Equal(500, ModelFixture.ByTable("EXECUTOR_ASSIGNMENTS").GetProperties().Single(p => Col(p) == "EndReason").GetMaxLength());
    }

    [Fact]
    public void M6_DecimalPrecisions()
    {
        var alloc = ModelFixture.ByTable("BENEFICIARY_ASSIGNMENTS").GetProperties().Single(p => Col(p) == "Allocation");
        Assert.Equal((5, 2), (alloc.GetPrecision(), alloc.GetScale()));
        var amount = ModelFixture.ByTable("PAYMENT_TRANSACTIONS").GetProperties().Single(p => Col(p) == "Amount");
        Assert.Equal((18, 2), (amount.GetPrecision(), amount.GetScale()));
        var price = ModelFixture.ByTable("SUBSCRIPTION_PLANS").GetProperties().Single(p => Col(p) == "Price");
        Assert.Equal((18, 2), (price.GetPrecision(), price.GetScale()));
    }

    [Fact]
    public void M6_AllDateTimePropertiesUseUtcConverter()
    {
        var missing = new List<string>();
        foreach (var e in Entities)
        {
            foreach (var p in e.GetProperties().Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTime)))
            {
                if (p.GetValueConverter()?.GetType().Name?.EndsWith("UtcDateTimeConverter") != true)
                {
                    missing.Add($"{Table(e)}.{Col(p)}");
                }
            }
        }

        Assert.True(missing.Count == 0, string.Join(", ", missing));
    }

    // ---------------- M7 name length ----------------

    [Fact]
    public void M7_AllDatabaseNamesAreAtMost63Characters()
    {
        var names = new List<string>();
        foreach (var e in Entities)
        {
            names.Add("table:" + Table(e));
            names.AddRange(e.GetProperties().Select(p => "column:" + Col(p)));
            names.AddRange(e.GetIndexes().Select(i => "index:" + i.GetDatabaseName()));
            names.AddRange(e.GetKeys().Select(k => "key:" + k.GetName()));
            names.AddRange(e.GetForeignKeys().Select(f => "fk:" + f.GetConstraintName()));
            names.AddRange(e.GetCheckConstraints().Select(c => "check:" + c.Name));
        }

        var tooLong = names.Where(n => n[(n.IndexOf(':') + 1)..].Length > 63).ToList();
        Assert.True(tooLong.Count == 0, string.Join(", ", tooLong));
    }

    [Fact]
    public void M5_EveryColumnReferencedInCheckOrFilterSqlExistsOnItsTable()
    {
        var bad = new List<string>();
        foreach (var e in Entities)
        {
            var columns = e.GetProperties().Select(Col).ToHashSet();
            var sqls = e.GetCheckConstraints().Select(c => (c.Name!, c.Sql))
                .Concat(e.GetIndexes().Where(i => i.GetFilter() is not null).Select(i => (i.GetDatabaseName()!, i.GetFilter()!)));
            foreach (var (name, sql) in sqls)
            {
                var withoutLiterals = Regex.Replace(sql, "'[^']*'", string.Empty);
                var refs = Regex.Matches(withoutLiterals, @"\[([^\]]+)\]|""([^""]+)""")
                    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
                    .ToList();
                bad.AddRange(refs.Where(r => !columns.Contains(r)).Select(r => $"{Table(e)}:{name} references unknown column {r}"));
                Assert.True(refs.Any(), $"{name} references no column");
            }
        }

        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    [Fact]
    public void M7_EveryRelationshipDeclaresOnDeleteExplicitly_NoClientSetNull()
    {
        foreach (var e in Entities)
        {
            foreach (var fk in e.GetForeignKeys())
            {
                Assert.NotEqual(DeleteBehavior.ClientSetNull, fk.DeleteBehavior);
                Assert.NotEqual(DeleteBehavior.SetNull, fk.DeleteBehavior);
                Assert.NotEqual(DeleteBehavior.ClientCascade, fk.DeleteBehavior);
            }
        }
    }

    // ---------------- M9 status sets + role seed ----------------

    [Fact]
    public void M9_StatusSets_OpenAndTerminalCoverAllHandoverRequestStatusesWithoutOverlap()
    {
        var open = StatusSets.OpenHandoverRequest.ToHashSet();
        var terminal = StatusSets.TerminalHandoverRequest.ToHashSet();
        Assert.Empty(open.Intersect(terminal));
        Assert.Equal(Enum.GetValues<HandoverRequestStatus>().ToHashSet(), open.Union(terminal).ToHashSet());
        Assert.Equal(StatusSets.OpenHandoverRequest.Count, open.Count);
        Assert.Equal(StatusSets.TerminalHandoverRequest.Count, terminal.Count);
        Assert.Equal(6, open.Count);
        Assert.Equal(4, terminal.Count);
        Assert.Equal(
            new HashSet<ExecutorAssignmentStatus> { ExecutorAssignmentStatus.Pending, ExecutorAssignmentStatus.Active },
            StatusSets.OpenExecutorAssignment.ToHashSet());
    }

    [Fact]
    public void M9_RoleSeedHasFiveFixedRows()
    {
        var seed = ModelFixture.ByTable("ROLES").GetSeedData().ToList();
        Assert.Equal(5, seed.Count);
        var map = seed.ToDictionary(s => (int)s["RoleId"]!, s => (string)s["RoleName"]!);
        Assert.Equal(
            new Dictionary<int, string> { [1] = "Admin", [2] = "Owner", [3] = "Executor", [4] = "Beneficiary", [5] = "LegalVerifier" },
            map);
    }
}
