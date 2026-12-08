using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>Audit-log API (§13), audit-per-mutation guarantees, actor-from-JWT and no-leak checks.</summary>
public sealed class AdminAuditAndSecurityIntegrationTests : AdminIntegrationTestBase
{
    // -------------------------------------------------------- audit per action

    [Fact]
    public async Task Given_EveryAdminMutation_When_Executed_Then_OneAdminAuditEntryWithActorFromJwt()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Executor);
        var (exec2, _) = await SeedAndLoginAsync("Exec Two", "exec2", RoleNames.Executor);
        var setup = await OpenDraftCaseAsync();
        var alertId = await WithDbAsync(async db =>
        {
            var a = new SecurityAlert { RuleCode = "R", Severity = SecurityAlertSeverity.High, Status = SecurityAlertStatus.Open, Details = "d" };
            db.SecurityAlerts.Add(a);
            await db.SaveChangesAsync();
            return a.AlertId;
        });

        // Hostile extra fields claiming another actor must be ignored.
        var spoof = new { actorUserId = target.UserId, userId = target.UserId, resolvedBy = target.UserId, updatedBy = target.UserId, assignedByUserId = target.UserId };
        var steps = new List<(string Action, Func<Task<HttpResponseMessage>> Call)>
        {
            (AuditActions.AdminUserCreated, () => PostJsonAsync($"{Base}/users", new { fullName = "N", email = NewEmail("n"), role = RoleNames.Executor, spoof.actorUserId }, adminToken)),
            (AuditActions.AdminRolesChanged, () => PutJsonAsync($"{Base}/users/{target.UserId}/roles", new { roles = new[] { RoleNames.Executor, RoleNames.Owner }, spoof.actorUserId }, adminToken)),
            (AuditActions.AdminProfessionalProfileUpdated, () => PutJsonAsync($"{Base}/users/{target.UserId}/professional-profile", new { maxActiveCases = 3, isAcceptingCases = true, spoof.actorUserId }, adminToken)),
            (AuditActions.AdminUserLocked, () => PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "r", spoof.actorUserId }, adminToken)),
            (AuditActions.AdminUserUnlocked, () => PostJsonAsync($"{Base}/users/{target.UserId}/unlock", new { spoof.actorUserId }, adminToken)),
            (AuditActions.AdminSettingChanged, () => PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = "10", spoof.updatedBy }, adminToken)),
            (AuditActions.AdminCaseReassigned, () => PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/reassign-executor", new { executorUserId = exec2.UserId, reason = "r", spoof.assignedByUserId }, adminToken)),
            (AuditActions.AdminCaseCancelled, () => PostJsonAsync($"{Base}/handover-cases/{setup.CaseId}/cancel", new { reason = "r", spoof.actorUserId }, adminToken)),
            (AuditActions.AdminSecurityAlertResolved, () => PostJsonAsync($"{Base}/security-alerts/{alertId}/resolve", new { note = "n", spoof.resolvedBy }, adminToken)),
            (AuditActions.AdminIntegrationChecked, () => PostJsonAsync($"{Base}/integrations/notary/check", null, adminToken)),
            (AuditActions.AdminUserDeleted, () => DeleteAsync($"{Base}/users/{target.UserId}", adminToken)),
        };

        var failures = new List<string>();
        foreach (var (action, call) in steps)
        {
            var resp = await call();
            if (!resp.IsSuccessStatusCode)
            {
                failures.Add($"{action}: HTTP {(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}");
                continue;
            }

            var logs = await AuditsAsync(action);
            if (logs.Count != 1)
            {
                failures.Add($"{action}: expected 1 audit, found {logs.Count}");
            }
            else if (logs[0].UserId != admin.UserId || logs[0].Result != AuditResults.Success)
            {
                failures.Add($"{action}: actor={logs[0].UserId} result={logs[0].Result}");
            }
        }

        Assert.Empty(failures);

        // Side-effect fields were set from the JWT actor too.
        await WithDbAsync(async db =>
        {
            Assert.Equal(admin.UserId, (await db.SecurityAlerts.SingleAsync(a => a.AlertId == alertId)).ResolvedBy);
            Assert.Equal(admin.UserId, (await db.SystemSettings.SingleAsync(s => s.Key == "handover.coolingOffHours")).UpdatedBy);
            Assert.Equal(admin.UserId, (await db.ExecutorAssignments.SingleAsync(a => a.ExecutorId == exec2.UserId)).AssignedByUserId);
            Assert.Equal(admin.UserId, (await db.HandoverRequests.SingleAsync(r => r.RequestId == setup.CaseId)).CancelledByUserId);
        });
    }

    // -------------------------------------------------------------- audit API

    private async Task<(int AdminId, string AdminToken, int TargetId)> SeedAuditTrailAsync()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Executor);

        await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "r" }, adminToken);
        Time.Advance(TimeSpan.FromDays(1));
        adminToken = await LoginTokenAsync(admin.Email);
        await PostJsonAsync($"{Base}/users/{target.UserId}/unlock", null, adminToken);
        Time.Advance(TimeSpan.FromDays(1));
        adminToken = await LoginTokenAsync(admin.Email);
        await PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = "5" }, adminToken);

        // The access token is short-lived and the shared clock moved forward: sign in again.
        return (admin.UserId, await LoginTokenAsync(admin.Email), target.UserId);
    }

    [Fact]
    public async Task Given_AuditTrail_When_ListingWithFilters_Then_ResultsMatchFiltersAndOrderIsNewestFirst()
    {
        var (adminId, adminToken, targetId) = await SeedAuditTrailAsync();

        var byAction = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.AdminUserLocked}", adminToken));
        Assert.Equal(1, byAction.GetProperty("totalCount").GetInt32());
        var entry = byAction.GetProperty("items")[0];
        Assert.Equal(adminId, entry.GetProperty("actorUserId").GetInt32());
        Assert.Equal("System Admin", Str(entry, "actorName"));
        Assert.Equal("User", Str(entry, "entityType"));
        Assert.Equal(targetId, entry.GetProperty("entityId").GetInt32());
        Assert.Equal("Target", Str(entry, "entityName"));
        Assert.Equal("Success", Str(entry, "result"));

        var byEntity = await JsonAsync(await GetAsync($"{Base}/audit-logs?entityType=User&entityId={targetId}", adminToken));
        var entityActions = byEntity.GetProperty("items").EnumerateArray().Select(i => Str(i, "action")).ToList();
        Assert.Contains(AuditActions.AdminUserLocked, entityActions);
        Assert.Contains(AuditActions.AdminUserUnlocked, entityActions);
        Assert.All(byEntity.GetProperty("items").EnumerateArray(), i => Assert.Equal(targetId, i.GetProperty("entityId").GetInt32()));

        var byActor = await JsonAsync(await GetAsync($"{Base}/audit-logs?actorUserId={adminId}&outcome=Success", adminToken));
        Assert.True(byActor.GetProperty("totalCount").GetInt32() >= 3);
        Assert.All(byActor.GetProperty("items").EnumerateArray(), i => Assert.Equal(adminId, i.GetProperty("actorUserId").GetInt32()));

        var none = await JsonAsync(await GetAsync($"{Base}/audit-logs?action=Admin.DoesNotExist", adminToken));
        Assert.Equal(0, none.GetProperty("totalCount").GetInt32());

        var all = await JsonAsync(await GetAsync($"{Base}/audit-logs?pageSize=100", adminToken));
        var timestamps = all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("timestamp").GetDateTime()).ToList();
        Assert.Equal(timestamps.OrderByDescending(t => t).ToList(), timestamps);
    }

    [Fact]
    public async Task Given_AuditTrailOverSeveralDays_When_FilteringByTimeRange_Then_OnlyEntriesInRange()
    {
        var (_, adminToken, _) = await SeedAuditTrailAsync();
        var day0 = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

        var settingOnly = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.AdminSettingChanged}&from={day0.AddDays(2):yyyy-MM-ddTHH:mm:ssZ}", adminToken));
        Assert.Equal(1, settingOnly.GetProperty("totalCount").GetInt32());

        var upToDay1 = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.AdminSettingChanged}&to={day0.AddDays(1):yyyy-MM-ddTHH:mm:ssZ}", adminToken));
        Assert.Equal(0, upToDay1.GetProperty("totalCount").GetInt32());

        var window = await JsonAsync(await GetAsync(
            $"{Base}/audit-logs?action={AuditActions.AdminUserUnlocked}&from={day0.AddDays(1):yyyy-MM-ddTHH:mm:ssZ}&to={day0.AddDays(2):yyyy-MM-ddTHH:mm:ssZ}", adminToken));
        Assert.Equal(1, window.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Given_InvalidAuditQuery_When_Listing_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var failures = new List<string>();
        foreach (var query in new[]
        {
            "from=2026-12-05T00:00:00Z&to=2026-12-01T00:00:00Z",
            "from=not-a-date",
            "page=0", "pageSize=0", "pageSize=101", "actorUserId=abc",
            $"action={new string('a', 101)}", $"entityType={new string('e', 51)}", $"outcome={new string('o', 21)}",
        })
        {
            var resp = await GetAsync($"{Base}/audit-logs?{query}", adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{query} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_ManyEntries_When_Paging_Then_PagesDisjointAndComplete()
    {
        var (_, adminToken, _) = await SeedAuditTrailAsync();
        var total = (await JsonAsync(await GetAsync($"{Base}/audit-logs", adminToken))).GetProperty("totalCount").GetInt32();
        Assert.True(total >= 4);

        var seen = new List<long>();
        for (var page = 1; page <= (total + 1) / 2; page++)
        {
            var body = await JsonAsync(await GetAsync($"{Base}/audit-logs?page={page}&pageSize=2", adminToken));
            Assert.Equal(page, body.GetProperty("page").GetInt32());
            Assert.Equal(2, body.GetProperty("pageSize").GetInt32());
            seen.AddRange(body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("logId").GetInt64()));
        }

        Assert.Equal(total, seen.Count);
        Assert.Equal(total, seen.Distinct().Count());
    }

    [Fact]
    public async Task Given_AuditEntry_When_GettingById_Then_DetailReturned_And404ForUnknown()
    {
        var (_, adminToken, _) = await SeedAuditTrailAsync();
        var list = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.AdminUserLocked}", adminToken));
        var logId = list.GetProperty("items")[0].GetProperty("logId").GetInt64();

        var resp = await GetAsync($"{Base}/audit-logs/{logId}", adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal(logId, body.GetProperty("logId").GetInt64());
        Assert.Equal(AuditActions.AdminUserLocked, Str(body, "action"));
        Assert.Equal("Target", Str(body, "entityName"));
        Assert.False(string.IsNullOrEmpty(Str(body, "actorEmail")));

        await AssertProblemAsync(await GetAsync($"{Base}/audit-logs/999999999", adminToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_DeniedAndFailedEntries_When_FilteringByOutcome_Then_Returned()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (u, _) = await SeedAndLoginAsync("U", "u", RoleNames.Owner);
        var now = Time.GetUtcNow().UtcDateTime;
        await WithDbAsync(async db =>
        {
            db.AuditLogs.Add(new AuditLog { UserId = u.UserId, Action = "Legal.Approved", Result = AuditResults.Denied, Timestamp = now });
            db.AuditLogs.Add(new AuditLog { UserId = null, Action = AuditActions.LoginFailed, Result = AuditResults.Failure, Timestamp = now });
            await db.SaveChangesAsync();
        });

        var denied = await JsonAsync(await GetAsync($"{Base}/audit-logs?outcome=Denied", adminToken));
        Assert.Equal(1, denied.GetProperty("totalCount").GetInt32());

        // An entry without an actor (anonymous failure) is listable and its actor fields are null.
        var anon = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.LoginFailed}&outcome=Failure", adminToken));
        Assert.True(anon.GetProperty("totalCount").GetInt32() >= 1);
        Assert.Contains(anon.GetProperty("items").EnumerateArray(), i => i.GetProperty("actorUserId").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Given_AuditEntriesForVariousEntities_When_ListingAndGettingById_Then_EntityNameResolvedWithoutSecrets()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var setup = await OpenDraftCaseAsync();

        var caseLogs = await JsonAsync(await GetAsync($"{Base}/audit-logs?entityType=HandoverRequest&entityId={setup.CaseId}", adminToken));
        var caseEntry = caseLogs.GetProperty("items")[0];
        Assert.Contains("Admin Case Vault", Str(caseEntry, "entityName"));

        var assignLogs = await JsonAsync(await GetAsync($"{Base}/audit-logs?entityType=ExecutorAssignment&entityId={setup.AssignmentId}", adminToken));
        var assignEntry = assignLogs.GetProperty("items")[0];
        Assert.Equal("Admin Case Vault (Exec One)", Str(assignEntry, "entityName"));

        var assignLogId = assignEntry.GetProperty("logId").GetInt64();
        var assignDetail = await JsonAsync(await GetAsync($"{Base}/audit-logs/{assignLogId}", adminToken));
        Assert.Equal("Admin Case Vault (Exec One)", Str(assignDetail, "entityName"));

        await PutJsonAsync($"{Base}/settings/handover.coolingOffHours", new { value = "6" }, adminToken);
        var settingLogs = await JsonAsync(await GetAsync($"{Base}/audit-logs?action={AuditActions.AdminSettingChanged}", adminToken));
        Assert.Equal(JsonValueKind.Null, settingLogs.GetProperty("items")[0].GetProperty("entityName").ValueKind);
    }

    // ----------------------------------------------------------------- no leaks

    [Fact]
    public async Task Given_PopulatedSystem_When_AdminReadsEveryGetEndpoint_Then_NoCredentialsTokensOrSecretsLeak()
    {
        var (_, adminToken) = await SeedAdminAsync();
        await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier);
        var setup = await OpenDraftCaseAsync();
        await SubmitForLegalAsync(setup);
        await PostJsonAsync($"{Base}/integrations/digital-signature/check", null, adminToken);
        await PostJsonAsync($"{Base}/users", new { fullName = "Prov", email = NewEmail("prov"), role = RoleNames.Executor }, adminToken);
        var userId = setup.Owner.UserId;
        var logId = await WithDbAsync(db => db.AuditLogs.Select(a => a.LogId).FirstAsync());

        var paths = new[]
        {
            "users", $"users/{userId}", "handover-cases", $"handover-cases/{setup.CaseId}", "stats", "rbac-matrix",
            "settings", "settings/encryption", "settings/backup", "settings/dead-man-switch",
            "security-alerts", "integrations", "audit-logs?pageSize=100", $"audit-logs/{logId}",
        };

        var jwtLike = new Regex(@"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.");
        var forbidden = new[]
        {
            "passwordHash", "PBKDF2", "AQAAAA", DefaultPassword, "securityStamp", "refreshToken", "tokenHash", "otpHash",
            "encryptedPayload", "encryptedKey", "privateKey", "top-secret", "Deliver sealed instructions", "storagePath", "storedPath",
            "Jwt:SigningKey", "ConnectionString",
        };

        var failures = new List<string>();
        foreach (var path in paths)
        {
            var resp = await GetAsync($"{Base}/{path}", adminToken);
            var text = await resp.Content.ReadAsStringAsync();
            if (resp.StatusCode != HttpStatusCode.OK)
            {
                failures.Add($"{path}: HTTP {(int)resp.StatusCode}");
                continue;
            }

            failures.AddRange(forbidden.Where(f => text.Contains(f, StringComparison.OrdinalIgnoreCase)).Select(f => $"{path}: leaks '{f}'"));
            if (jwtLike.IsMatch(text))
            {
                failures.Add($"{path}: contains a JWT-looking token");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_ProblemResponses_When_AdminCallsFail_Then_NoStackTraceOrInternals()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var responses = new[]
        {
            await GetAsync($"{Base}/users/999999", adminToken),
            await PostJsonAsync($"{Base}/users", new { fullName = "", email = "bad", role = "Staff" }, adminToken),
            await PutJsonAsync($"{Base}/settings/nope", new { value = "1" }, adminToken),
            await PostJsonAsync($"{Base}/handover-cases/999999/cancel", new { reason = "x" }, adminToken),
        };

        foreach (var resp in responses)
        {
            var text = await resp.Content.ReadAsStringAsync();
            Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);
            foreach (var marker in new[] { "   at ", "Npgsql", "EntityFramework", "System.", "StackTrace", "Exception" })
            {
                Assert.DoesNotContain(marker, text, StringComparison.Ordinal);
            }
        }
    }
}
