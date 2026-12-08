using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>ADM-2..4: settings/policies, security alerts, integrations, stats and the RBAC matrix.</summary>
public sealed class AdminGovernanceIntegrationTests : AdminIntegrationTestBase
{
    // ------------------------------------------------------------------ stats

    [Fact]
    public async Task Given_KnownData_When_GettingStats_Then_CountsMatchDatabase()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var empty = await JsonAsync(await GetAsync($"{Base}/stats", adminToken));
        Assert.Equal(1, empty.GetProperty("totalUsers").GetInt32());
        Assert.Equal(0, empty.GetProperty("totalVaults").GetInt32());
        Assert.Equal(0, empty.GetProperty("totalHandoverCases").GetInt32());

        var setup = await OpenDraftCaseAsync(); // admin + owner + executor + beneficiary, 1 vault UnderHandover, 1 open case
        await PostJsonAsync($"{Base}/users/{setup.Executor.UserId}/lock", new { reason = "x" }, adminToken);
        await WithDbAsync(async db =>
        {
            db.SecurityAlerts.Add(new SecurityAlert { RuleCode = "R", Severity = SecurityAlertSeverity.Low, Status = SecurityAlertStatus.Open, Details = "d" });
            db.SecurityAlerts.Add(new SecurityAlert { RuleCode = "R", Severity = SecurityAlertSeverity.Low, Status = SecurityAlertStatus.Resolved, Details = "d" });
            await db.SaveChangesAsync();
        });

        var s = await JsonAsync(await GetAsync($"{Base}/stats", adminToken));

        Assert.Equal(4, s.GetProperty("totalUsers").GetInt32());
        Assert.Equal(3, s.GetProperty("activeUsers").GetInt32());
        Assert.Equal(1, s.GetProperty("lockedUsers").GetInt32());
        Assert.Equal(1, s.GetProperty("totalVaults").GetInt32());
        Assert.Equal(0, s.GetProperty("activeVaults").GetInt32());
        Assert.Equal(1, s.GetProperty("underHandoverVaults").GetInt32());
        Assert.Equal(0, s.GetProperty("releasedVaults").GetInt32());
        Assert.Equal(0, s.GetProperty("closedVaults").GetInt32());
        Assert.Equal(1, s.GetProperty("totalHandoverCases").GetInt32());
        Assert.Equal(1, s.GetProperty("openHandoverCases").GetInt32());
        Assert.Equal(0, s.GetProperty("pendingLegalCases").GetInt32());
        Assert.Equal(0, s.GetProperty("completedHandoverCases").GetInt32());
        Assert.Equal(1, s.GetProperty("openSecurityAlerts").GetInt32());

        // Cancelling the case moves it out of "open" and returns the vault to Active.
        await PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "x" }, adminToken);
        var after = await JsonAsync(await GetAsync($"{Base}/stats", adminToken));
        Assert.Equal(0, after.GetProperty("openHandoverCases").GetInt32());
        Assert.Equal(1, after.GetProperty("totalHandoverCases").GetInt32());
        Assert.Equal(1, after.GetProperty("activeVaults").GetInt32());
    }

    // ------------------------------------------------------------ rbac matrix

    [Fact]
    public async Task Given_Admin_When_GettingRbacMatrix_Then_ExactlyTheFiveRoles_NoStaff_AndAdminCannotReadSecrets()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var resp = await GetAsync($"{Base}/rbac-matrix", adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var matrix = (await JsonAsync(resp)).EnumerateArray().ToList();
        var roles = matrix.Select(m => Str(m, "role")).OrderBy(r => r).ToArray();
        Assert.Equal(RoleNames.All.OrderBy(r => r).ToArray(), roles);
        Assert.DoesNotContain("Staff", roles);

        Assert.All(matrix, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(m, "description")));
            var caps = m.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()!).ToList();
            Assert.NotEmpty(caps);
            Assert.Equal(caps.Count, caps.Distinct().Count());
        });

        var adminCaps = matrix.Single(m => Str(m, "role") == RoleNames.Admin).GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.DoesNotContain(adminCaps, c => c.Contains("secret", StringComparison.OrdinalIgnoreCase) || c.StartsWith("assets:", StringComparison.Ordinal));
        Assert.Contains("admin:audit-logs:read", adminCaps);
    }

    // --------------------------------------------------------------- settings

    [Fact]
    public async Task Given_ValidKeyValues_When_PuttingSetting_Then_UpsertedOnce_Audited_AndListed()
    {
        var (admin, adminToken) = await SeedAdminAsync();

        var first = await PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = "48" }, adminToken);
        await AssertStatusAsync(first, HttpStatusCode.OK);
        var firstBody = await JsonAsync(first);
        Assert.Equal("handover.coolingOffHours", Str(firstBody, "key"));
        Assert.Equal("48", Str(firstBody, "value"));
        Assert.Equal(admin.UserId, firstBody.GetProperty("updatedBy").GetInt32());

        var second = await PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = " 72 " }, adminToken);
        await AssertStatusAsync(second, HttpStatusCode.OK);
        Assert.Equal("72", Str(await JsonAsync(second), "value"));

        await AssertStatusAsync(await PutJsonAsync($"{Base}/settings/handover.executorAcceptSlaDays", new { value = "10" }, adminToken), HttpStatusCode.OK);
        await AssertStatusAsync(await PutJsonAsync($"{Base}/settings/handover.executorMaxActiveCases", new { value = "3" }, adminToken), HttpStatusCode.OK);
        await AssertStatusAsync(await PutJsonAsync($"{Base}/settings/handover.legalMaxActiveCases", new { value = "4" }, adminToken), HttpStatusCode.OK);

        var list = (await JsonAsync(await GetAsync($"{Base}/settings", adminToken))).EnumerateArray().ToList();
        Assert.Single(list, s => Str(s, "key") == "handover.coolingOffHours");
        Assert.Equal("72", Str(list.Single(s => Str(s, "key") == "handover.coolingOffHours"), "value"));
        Assert.Equal(4, list.Count(s => Str(s, "key").StartsWith("handover.", StringComparison.Ordinal)));

        var audits = await AuditsAsync(AuditActions.AdminSettingChanged);
        Assert.Equal(5, audits.Count);
        Assert.All(audits, a => Assert.Equal(admin.UserId, a.UserId));
    }

    [Fact]
    public async Task Given_InvalidKeyOrValue_When_PuttingSetting_Then_400_AndNothingStored()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var cases = new (string Key, object Body)[]
        {
            ("unknown.key", new { value = "1" }),
            ("handover.coolingOffHours", new { value = "abc" }),
            ("handover.coolingOffHours", new { value = "-1" }),
            ("handover.coolingOffHours", new { value = "721" }),
            ("handover.executorAcceptSlaDays", new { value = "0" }),
            ("handover.executorAcceptSlaDays", new { value = "91" }),
            ("handover.executorMaxActiveCases", new { value = "0" }),
            ("handover.legalMaxActiveCases", new { value = "101" }),
            ("handover.legalMaxActiveCases", new { value = "1.5" }),
            ("handover.coolingOffHours", new { value = "" }),
            ("handover.coolingOffHours", new { value = new string('9', 2001) }),
            ("encryption.policy", new { value = "not json" }),
            ("encryption.policy", new { value = "null" }),
            ("encryption.policy", new { value = "{\"activeKekVersion\":0,\"keyRotationDays\":90,\"enforceAtRestEncryption\":true}" }),
            ("backup.policy", new { value = "{\"enabled\":true,\"schedule\":\"\",\"retentionDays\":30,\"destinationRegion\":\"eu\"}" }),
            ("deadManSwitch.defaults", new { value = "{\"defaultFrequencyDays\":0,\"defaultGracePeriodDays\":1,\"reminderBeforeDays\":1,\"executorAcceptSlaDays\":1,\"coolingOffHours\":1}" }),
        };

        var failures = new List<string>();
        foreach (var (key, body) in cases)
        {
            var resp = await PutJsonAsync($"{Base}/settings/{key}", body, adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{key} {JsonSerializer.Serialize(body)} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
        Assert.Equal(0, await WithDbAsync(db => db.SystemSettings.CountAsync()));
        Assert.Empty(await AuditsAsync(AuditActions.AdminSettingChanged));
    }

    [Fact]
    public async Task Given_PolicyJsonSetViaGenericKey_When_ReadingTypedEndpoint_Then_SameValues()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var json = "{\"activeKekVersion\":1,\"keyRotationDays\":30,\"enforceAtRestEncryption\":true}";

        await AssertStatusAsync(await PutJsonAsync($"{Base}/settings/encryption.policy", new { value = json }, adminToken), HttpStatusCode.OK);

        var enc = await JsonAsync(await GetAsync($"{Base}/settings/encryption", adminToken));
        Assert.Equal(30, enc.GetProperty("keyRotationDays").GetInt32());
    }

    [Fact]
    public async Task Given_NoStoredPolicy_When_GettingPolicies_Then_Defaults()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var enc = await JsonAsync(await GetAsync($"{Base}/settings/encryption", adminToken));
        Assert.True(enc.GetProperty("activeKekVersion").GetInt32() >= 1);
        Assert.True(enc.GetProperty("keyRotationDays").GetInt32() >= 1);
        Assert.True(enc.GetProperty("enforceAtRestEncryption").GetBoolean());

        var bak = await JsonAsync(await GetAsync($"{Base}/settings/backup", adminToken));
        Assert.True(bak.GetProperty("retentionDays").GetInt32() >= 1);
        Assert.False(string.IsNullOrWhiteSpace(Str(bak, "schedule")));

        var dms = await JsonAsync(await GetAsync($"{Base}/settings/dead-man-switch", adminToken));
        Assert.True(dms.GetProperty("defaultFrequencyDays").GetInt32() >= 1);
        Assert.True(dms.GetProperty("executorAcceptSlaDays").GetInt32() >= 1);
    }

    [Fact]
    public async Task Given_ValidPolicies_When_Updating_Then_PersistedReturnedAndAudited()
    {
        var (admin, adminToken) = await SeedAdminAsync();

        var enc = await PutJsonAsync($"{Base}/settings/encryption", new { activeKekVersion = 1, keyRotationDays = 45, enforceAtRestEncryption = true }, adminToken);
        await AssertStatusAsync(enc, HttpStatusCode.OK);
        Assert.Equal(45, (await JsonAsync(enc)).GetProperty("keyRotationDays").GetInt32());

        var bak = await PutJsonAsync($"{Base}/settings/backup",
            new { enabled = false, schedule = "  0 3 * * 1  ", retentionDays = 14, destinationRegion = " eu-west-1 " }, adminToken);
        await AssertStatusAsync(bak, HttpStatusCode.OK);
        var bakBody = await JsonAsync(bak);
        Assert.Equal("0 3 * * 1", Str(bakBody, "schedule"));
        Assert.Equal("eu-west-1", Str(bakBody, "destinationRegion"));

        var dms = await PutJsonAsync($"{Base}/settings/dead-man-switch",
            new { defaultFrequencyDays = 60, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = 12 }, adminToken);
        await AssertStatusAsync(dms, HttpStatusCode.OK);

        // Read back
        Assert.Equal(45, (await JsonAsync(await GetAsync($"{Base}/settings/encryption", adminToken))).GetProperty("keyRotationDays").GetInt32());
        var bakGet = await JsonAsync(await GetAsync($"{Base}/settings/backup", adminToken));
        Assert.False(bakGet.GetProperty("enabled").GetBoolean());
        Assert.Equal("0 3 * * 1", Str(bakGet, "schedule"));
        var dmsGet = await JsonAsync(await GetAsync($"{Base}/settings/dead-man-switch", adminToken));
        Assert.Equal(60, dmsGet.GetProperty("defaultFrequencyDays").GetInt32());
        Assert.Equal(12, dmsGet.GetProperty("coolingOffHours").GetInt32());

        var audits = await AuditsAsync(AuditActions.AdminSettingChanged);
        Assert.Equal(3, audits.Count);
        Assert.All(audits, a => Assert.Equal(admin.UserId, a.UserId));
        Assert.Equal(3, await WithDbAsync(db => db.SystemSettings.CountAsync()));
    }

    [Fact]
    public async Task Given_OutOfRangePolicies_When_Updating_Then_400_AndStoredPolicyUnchanged()
    {
        var (_, adminToken) = await SeedAdminAsync();
        await PutJsonAsync($"{Base}/settings/encryption", new { activeKekVersion = 1, keyRotationDays = 45, enforceAtRestEncryption = true }, adminToken);

        var bodies = new (string Path, object Body)[]
        {
            ("encryption", new { activeKekVersion = 0, keyRotationDays = 45, enforceAtRestEncryption = true }),
            ("encryption", new { activeKekVersion = 1, keyRotationDays = 0, enforceAtRestEncryption = true }),
            ("encryption", new { activeKekVersion = 1, keyRotationDays = 3651, enforceAtRestEncryption = true }),
            ("backup", new { enabled = true, schedule = "", retentionDays = 30, destinationRegion = "eu" }),
            ("backup", new { enabled = true, schedule = "0 2 * * *", retentionDays = 0, destinationRegion = "eu" }),
            ("backup", new { enabled = true, schedule = "0 2 * * *", retentionDays = 3651, destinationRegion = "eu" }),
            ("backup", new { enabled = true, schedule = "0 2 * * *", retentionDays = 30, destinationRegion = "  " }),
            ("dead-man-switch", new { defaultFrequencyDays = 0, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = 12 }),
            ("dead-man-switch", new { defaultFrequencyDays = 366, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = 12 }),
            ("dead-man-switch", new { defaultFrequencyDays = 60, defaultGracePeriodDays = 181, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = 12 }),
            ("dead-man-switch", new { defaultFrequencyDays = 60, defaultGracePeriodDays = 10, reminderBeforeDays = 61, executorAcceptSlaDays = 4, coolingOffHours = 12 }),
            ("dead-man-switch", new { defaultFrequencyDays = 60, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 91, coolingOffHours = 12 }),
            ("dead-man-switch", new { defaultFrequencyDays = 60, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = 721 }),
            ("dead-man-switch", new { defaultFrequencyDays = 60, defaultGracePeriodDays = 10, reminderBeforeDays = 5, executorAcceptSlaDays = 4, coolingOffHours = -1 }),
        };

        var failures = new List<string>();
        foreach (var (path, body) in bodies)
        {
            var resp = await PutJsonAsync($"{Base}/settings/{path}", body, adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{path} {JsonSerializer.Serialize(body)} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
        Assert.Equal(45, (await JsonAsync(await GetAsync($"{Base}/settings/encryption", adminToken))).GetProperty("keyRotationDays").GetInt32());
        Assert.Equal(1, await WithDbAsync(db => db.SystemSettings.CountAsync()));
    }

    // ---------------------------------------------------------- security alerts

    private async Task<(long Open, long Resolved, long Medium)> SeedAlertsAsync(User? subject = null)
    {
        return await WithDbAsync(async db =>
        {
            var open = new SecurityAlert { RuleCode = "BRUTE_FORCE_LOGIN", Severity = SecurityAlertSeverity.High, Status = SecurityAlertStatus.Open, UserId = subject?.UserId, Details = "open high" };
            var resolved = new SecurityAlert { RuleCode = "BULK_DOWNLOAD", Severity = SecurityAlertSeverity.Low, Status = SecurityAlertStatus.Resolved, Details = "done", ResolvedAt = Time.GetUtcNow().UtcDateTime, ResolutionNote = "ok" };
            var medium = new SecurityAlert { RuleCode = "BULK_DOWNLOAD", Severity = SecurityAlertSeverity.Medium, Status = SecurityAlertStatus.Open, Details = "open medium" };
            db.SecurityAlerts.AddRange(open, resolved, medium);
            await db.SaveChangesAsync();
            return (open.AlertId, resolved.AlertId, medium.AlertId);
        });
    }

    [Fact]
    public async Task Given_Alerts_When_Listing_Then_FilteredAndPaged_WithUserEmail()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (subject, _) = await SeedAndLoginAsync("Subject", "subject", RoleNames.Owner);
        var ids = await SeedAlertsAsync(subject);

        var all = await JsonAsync(await GetAsync($"{Base}/security-alerts", adminToken));
        Assert.Equal(3, all.GetProperty("totalCount").GetInt32());

        var open = await JsonAsync(await GetAsync($"{Base}/security-alerts?status=open", adminToken));
        Assert.Equal(2, open.GetProperty("totalCount").GetInt32());

        var high = await JsonAsync(await GetAsync($"{Base}/security-alerts?severity=High", adminToken));
        Assert.Equal(1, high.GetProperty("totalCount").GetInt32());
        var item = high.GetProperty("items")[0];
        Assert.Equal(ids.Open, item.GetProperty("alertId").GetInt64());
        Assert.Equal(subject.Email, Str(item, "userEmail"));

        var both = await JsonAsync(await GetAsync($"{Base}/security-alerts?status=Resolved&severity=Low", adminToken));
        Assert.Equal(1, both.GetProperty("totalCount").GetInt32());

        var page = await JsonAsync(await GetAsync($"{Base}/security-alerts?page=2&pageSize=2", adminToken));
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Given_InvalidAlertQuery_When_Listing_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var failures = new List<string>();
        foreach (var query in new[] { "severity=Extreme", "severity=2", "status=Closed", "status=0", "page=0", "pageSize=0", "pageSize=101" })
        {
            var resp = await GetAsync($"{Base}/security-alerts?{query}", adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{query} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_OpenAlert_When_Resolving_Then_Resolved_Audited_AndSecondResolveConflicts()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var ids = await SeedAlertsAsync();

        var resp = await PostJsonAsync($"{Base}/security-alerts/{ids.Open}/resolve", new { note = "  False positive  " }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal("Resolved", Str(body, "status"));
        Assert.Equal(admin.UserId, body.GetProperty("resolvedBy").GetInt32());
        Assert.Equal("False positive", Str(body, "resolutionNote"));
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("resolvedAt").ValueKind);

        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminSecurityAlertResolved));
        Assert.Equal(admin.UserId, audit.UserId);

        await AssertProblemAsync(await PostJsonAsync($"{Base}/security-alerts/{ids.Open}/resolve", new { note = "again" }, adminToken), 409, "ALERT_ALREADY_RESOLVED");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/security-alerts/{ids.Resolved}/resolve", new { note = "again" }, adminToken), 409, "ALERT_ALREADY_RESOLVED");
        Assert.Single(await AuditsAsync(AuditActions.AdminSecurityAlertResolved));

        var stats = await JsonAsync(await GetAsync($"{Base}/stats", adminToken));
        Assert.Equal(1, stats.GetProperty("openSecurityAlerts").GetInt32());
    }

    [Fact]
    public async Task Given_OpenAlert_When_Resolving_Then_ResponseIncludesResolverName()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var ids = await SeedAlertsAsync();

        var resp = await PostJsonAsync($"{Base}/security-alerts/{ids.Open}/resolve", new { note = "ok" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal("System Admin", (await JsonAsync(resp)).GetProperty("resolvedByName").GetString());

        // The list shows the name, so the resolve response must agree with it.
        var list = await JsonAsync(await GetAsync($"{Base}/security-alerts?status=Resolved&severity=High", adminToken));
        Assert.Equal("System Admin", list.GetProperty("items")[0].GetProperty("resolvedByName").GetString());
    }

    [Fact]
    public async Task Given_BadResolveRequests_When_Resolving_Then_404_Or_400()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var ids = await SeedAlertsAsync();

        await AssertProblemAsync(await PostJsonAsync($"{Base}/security-alerts/999999/resolve", new { note = "x" }, adminToken), 404, "NOT_FOUND");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/security-alerts/{ids.Open}/resolve", new { note = "" }, adminToken), "note");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/security-alerts/{ids.Open}/resolve", new { note = new string('n', 1001) }, adminToken), "note");

        var status = await WithDbAsync(db => db.SecurityAlerts.Where(a => a.AlertId == ids.Open).Select(a => a.Status).SingleAsync());
        Assert.Equal(SecurityAlertStatus.Open, status);
    }

    // ------------------------------------------------------- alert scan (job)

    private async Task SeedAuditEventsAsync(int userId, string action, string result, int count)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < count; i++)
            {
                db.AuditLogs.Add(new AuditLog { UserId = userId, Action = action, Result = result, Timestamp = now });
            }

            await db.SaveChangesAsync();
        });
    }

    private async Task<int> RunScanAsync()
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAdminGovernanceService>().RunSecurityAlertScanAsync();
    }

    [Fact]
    public async Task Given_FiveFailedLoginsInAnHour_When_Scanning_Then_OneHighAlert_NotDuplicatedWhileOpen()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (victim, _) = await SeedAndLoginAsync("Victim", "victim", RoleNames.Owner);
        var (quiet, _) = await SeedAndLoginAsync("Quiet", "quiet", RoleNames.Owner);
        await SeedAuditEventsAsync(victim.UserId, AuditActions.LoginFailed, AuditResults.Failure, 5);
        await SeedAuditEventsAsync(quiet.UserId, AuditActions.LoginFailed, AuditResults.Failure, 4);

        Assert.Equal(1, await RunScanAsync());
        Assert.Equal(0, await RunScanAsync());

        var alerts = await JsonAsync(await GetAsync($"{Base}/security-alerts?status=Open", adminToken));
        Assert.Equal(1, alerts.GetProperty("totalCount").GetInt32());
        var alert = alerts.GetProperty("items")[0];
        Assert.Equal("BRUTE_FORCE_LOGIN", Str(alert, "ruleCode"));
        Assert.Equal("High", Str(alert, "severity"));
        Assert.Equal(victim.UserId, alert.GetProperty("userId").GetInt32());

        // Once resolved and the activity continues, a fresh alert is raised.
        var alertId = alert.GetProperty("alertId").GetInt64();
        await AssertStatusAsync(await PostJsonAsync($"{Base}/security-alerts/{alertId}/resolve", new { note = "handled" }, adminToken), HttpStatusCode.OK);
        Assert.Equal(1, await RunScanAsync());
    }

    [Fact]
    public async Task Given_BulkDownloadsAndDeniedAccess_When_Scanning_Then_MatchingRulesRaised_AndOldEventsIgnored()
    {
        var (_, _) = await SeedAdminAsync();
        var (downloader, _) = await SeedAndLoginAsync("Downloader", "dl", RoleNames.Beneficiary);
        var (prober, _) = await SeedAndLoginAsync("Prober", "probe", RoleNames.Executor);
        await SeedAuditEventsAsync(downloader.UserId, AuditActions.DocumentDownloaded, AuditResults.Success, 20);
        await SeedAuditEventsAsync(prober.UserId, AuditActions.HandoverSubmitted, AuditResults.Denied, 5);

        Assert.Equal(2, await RunScanAsync());
        var rules = await WithDbAsync(db => db.SecurityAlerts.AsNoTracking().OrderBy(a => a.RuleCode).ToListAsync());
        Assert.Equal(["BULK_DOWNLOAD", "REPEATED_ACCESS_DENIED"], rules.Select(r => r.RuleCode).ToArray());
        Assert.Equal(SecurityAlertSeverity.Medium, rules[0].Severity);
        Assert.Equal(SecurityAlertSeverity.High, rules[1].Severity);

        // Events older than one hour no longer count.
        var (old, _) = await SeedAndLoginAsync("Old", "old", RoleNames.Owner);
        await SeedAuditEventsAsync(old.UserId, AuditActions.LoginFailed, AuditResults.Failure, 6);
        Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await RunScanAsync());
    }

    // ----------------------------------------------------------- integrations

    [Fact]
    public async Task Given_FreshSystem_When_ListingIntegrations_Then_ThreeDefaultsNotChecked()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var list = (await JsonAsync(await GetAsync($"{Base}/integrations", adminToken))).EnumerateArray().ToList();

        Assert.Equal(["digital-signature", "ekyc", "notary"], list.Select(i => Str(i, "code")).OrderBy(c => c).ToArray());
        Assert.All(list, i =>
        {
            Assert.True(i.GetProperty("isEnabled").GetBoolean());
            Assert.Equal("NotChecked", Str(i, "lastCheckStatus"));
            Assert.Equal(JsonValueKind.Null, i.GetProperty("lastCheckedAt").ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(Str(i, "provider")));
        });
    }

    [Fact]
    public async Task Given_KnownIntegrations_When_Checking_Then_HealthyRecordedOnce_AndAudited()
    {
        var (admin, adminToken) = await SeedAdminAsync();

        foreach (var code in new[] { "ekyc", "digital-signature", "notary" })
        {
            var resp = await PostJsonAsync($"{Base}/integrations/{code}/check", null, adminToken);
            await AssertStatusAsync(resp, HttpStatusCode.OK);
            var body = await JsonAsync(resp);
            Assert.Equal(code, Str(body, "code"));
            Assert.True(body.GetProperty("healthy").GetBoolean());
            Assert.Equal("Healthy", Str(body, "status"));
        }

        // Upper-case code is accepted and normalised; repeated checks do not create duplicates.
        var upper = await PostJsonAsync($"{Base}/integrations/EKYC/check", null, adminToken);
        await AssertStatusAsync(upper, HttpStatusCode.OK);
        Assert.Equal("ekyc", Str(await JsonAsync(upper), "code"));
        Assert.Equal(3, await WithDbAsync(db => db.IntegrationSettings.CountAsync()));

        var list = (await JsonAsync(await GetAsync($"{Base}/integrations", adminToken))).EnumerateArray().ToList();
        Assert.All(list, i =>
        {
            Assert.Equal("Healthy", Str(i, "lastCheckStatus"));
            Assert.NotEqual(JsonValueKind.Null, i.GetProperty("lastCheckedAt").ValueKind);
        });

        var audits = await AuditsAsync(AuditActions.AdminIntegrationChecked);
        Assert.Equal(4, audits.Count);
        Assert.All(audits, a => Assert.Equal(admin.UserId, a.UserId));
    }

    [Fact]
    public async Task Given_UnknownIntegration_When_Checking_Then_404_AndNothingRecorded()
    {
        var (_, adminToken) = await SeedAdminAsync();

        await AssertProblemAsync(await PostJsonAsync($"{Base}/integrations/does-not-exist/check", null, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/integrations/smtp/check", null, adminToken), 404, "NOT_FOUND");

        Assert.Equal(0, await WithDbAsync(db => db.IntegrationSettings.CountAsync()));
        Assert.Empty(await AuditsAsync(AuditActions.AdminIntegrationChecked));
    }

    [Fact]
    public async Task Given_RuntimeSettings_When_CoolingOffOrKekUpdated_Then_EnforcedByRuntimeWorkflows()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var verifier = await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);

        // Set runtime cooling-off = 12 hours via Admin setting
        await AssertStatusAsync(
            await PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = "12" }, adminToken),
            HttpStatusCode.OK);

        // Unconfigured KEK version is rejected cleanly
        await AssertProblemAsync(
            await PutJsonAsync($"{Base}/settings/encryption", new { activeKekVersion = 99, keyRotationDays = 30, enforceAtRestEncryption = true }, adminToken),
            422,
            "INVALID_KEK_VERSION");

        // Approve the case without auto-release, then verify runtime cooling-off blocks immediate release
        await ApproveAndReleaseAsync(setup, [verifier], release: false);

        var blocked = await PostJsonAsync($"/api/v1/executor/cases/{setup.CaseId}/release", new { note = "too early" }, setup.ExecutorToken);
        await AssertProblemAsync(blocked, 409, "COOLING_OFF_ACTIVE");

        Time.Advance(TimeSpan.FromHours(13));
        var execToken = await LoginTokenAsync(setup.Executor.Email);
        var released = await PostJsonAsync($"/api/v1/executor/cases/{setup.CaseId}/release", new { note = "after cooling off" }, execToken);
        await AssertStatusAsync(released, HttpStatusCode.OK);
    }
}
