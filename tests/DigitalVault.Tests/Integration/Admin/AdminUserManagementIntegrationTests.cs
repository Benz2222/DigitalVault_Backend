using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>ADM-1: users, roles, lock/unlock and professional profile management.</summary>
public sealed class AdminUserManagementIntegrationTests : AdminIntegrationTestBase
{
    // ---------------------------------------------------------------- create

    [Fact]
    public async Task Given_Admin_When_CreatingExecutor_Then_201_WithDefaultProfile_NoSecretsLeaked_AndAudited()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var email = NewEmail("newexec").ToUpperInvariant();

        var resp = await PostJsonAsync($"{Base}/users", new { fullName = "  New Executor  ", email, role = "executor" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.Created);
        Assert.NotNull(resp.Headers.Location);
        var raw = await resp.Content.ReadAsStringAsync();
        var body = await JsonAsync(resp);
        Assert.Equal("New Executor", Str(body, "fullName"));
        Assert.Equal(email.ToLowerInvariant(), Str(body, "email"));
        Assert.Equal("Active", Str(body, "status"));
        Assert.Equal([RoleNames.Executor], body.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray());
        Assert.False(body.GetProperty("hasPassword").GetBoolean());
        var profile = body.GetProperty("professionalProfile");
        Assert.Equal("Executor", Str(profile, "professionType"));
        Assert.True(profile.GetProperty("isAcceptingCases").GetBoolean());
        Assert.True(profile.GetProperty("maxActiveCases").GetInt32() >= 1);
        Assert.Equal(admin.UserId, profile.GetProperty("verifiedBy").GetInt32());

        foreach (var forbidden in new[] { "passwordHash", "securityStamp", "setupCode", "otp" })
        {
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        }

        var audits = await AuditsAsync(AuditActions.AdminUserCreated);
        var audit = Assert.Single(audits);
        Assert.Equal(admin.UserId, audit.UserId);
        Assert.Equal(body.GetProperty("userId").GetInt32(), audit.EntityId);
        Assert.Equal(AuditResults.Success, audit.Result);
    }

    [Fact]
    public async Task Given_ProvisionedAccount_When_UserSetsPasswordWithEmailedCode_Then_CanLoginAndUseRole()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var email = NewEmail("setup").ToLowerInvariant();

        var created = await PostJsonAsync($"{Base}/users", new { fullName = "Setup Exec", email, role = RoleNames.Executor }, adminToken);
        await AssertStatusAsync(created, HttpStatusCode.Created);

        // The setup mail was sent to the new user's address with a code (and the code is not in the HTTP response).
        Assert.Equal(1, Mail.CountFor(email));
        var code = Mail.LastCodeFor(email);

        // Cannot log in before a password exists.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync("/api/v1/auth/login", new { email, password = DefaultPassword })).StatusCode);

        var reset = await PostJsonAsync("/api/v1/auth/password/reset", new { email, code, newPassword = DefaultPassword });
        Assert.True(reset.IsSuccessStatusCode, await reset.Content.ReadAsStringAsync());

        var token = await LoginTokenAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/executor/assignments", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync($"{Base}/users", token)).StatusCode);
    }

    [Fact]
    public async Task Given_Admin_When_CreatingLegalVerifierAndAdmin_Then_VerifierHasProfile_AdminHasNone()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var ver = await PostJsonAsync($"{Base}/users", new
        {
            fullName = "Notary",
            email = NewEmail("notary"),
            role = RoleNames.LegalVerifier,
            profile = new { maxActiveCases = 7, isAcceptingCases = false, licenseNumber = "LIC-9", organization = "Org" },
        }, adminToken);
        await AssertStatusAsync(ver, HttpStatusCode.Created);
        var verProfile = (await JsonAsync(ver)).GetProperty("professionalProfile");
        Assert.Equal("LegalVerifier", Str(verProfile, "professionType"));
        Assert.Equal(7, verProfile.GetProperty("maxActiveCases").GetInt32());
        Assert.False(verProfile.GetProperty("isAcceptingCases").GetBoolean());
        Assert.Equal("LIC-9", Str(verProfile, "licenseNumber"));

        var admin2 = await PostJsonAsync($"{Base}/users", new { fullName = "Admin 2", email = NewEmail("admin2"), role = RoleNames.Admin }, adminToken);
        await AssertStatusAsync(admin2, HttpStatusCode.Created);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await JsonAsync(admin2)).GetProperty("professionalProfile").ValueKind);
    }

    [Fact]
    public async Task Given_InvalidCreateRequests_When_Posting_Then_400_AndNoUserCreated()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var before = await WithDbAsync(db => db.Users.CountAsync());

        var cases = new (string Name, object Body, string Field)[]
        {
            ("bad email", new { fullName = "X", email = "not-an-email", role = RoleNames.Executor }, "email"),
            ("empty email", new { fullName = "X", email = "", role = RoleNames.Executor }, "email"),
            ("empty name", new { fullName = "", email = NewEmail("a"), role = RoleNames.Executor }, "fullName"),
            ("name too long", new { fullName = new string('n', 101), email = NewEmail("a"), role = RoleNames.Executor }, "fullName"),
            ("empty role", new { fullName = "X", email = NewEmail("a"), role = "" }, "role"),
            ("unknown role", new { fullName = "X", email = NewEmail("a"), role = "Staff" }, "role"),
            ("owner not provisionable", new { fullName = "X", email = NewEmail("a"), role = RoleNames.Owner }, "role"),
            ("beneficiary not provisionable", new { fullName = "X", email = NewEmail("a"), role = RoleNames.Beneficiary }, "role"),
            ("cap 0", new { fullName = "X", email = NewEmail("a"), role = RoleNames.Executor, profile = new { maxActiveCases = 0 } }, "profile.maxActiveCases"),
            ("cap 101", new { fullName = "X", email = NewEmail("a"), role = RoleNames.Executor, profile = new { maxActiveCases = 101 } }, "profile.maxActiveCases"),
        };

        var failures = new List<string>();
        foreach (var (name, body, field) in cases)
        {
            var resp = await PostJsonAsync($"{Base}/users", body, adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{name}: expected 400, got {(int)resp.StatusCode}");
                continue;
            }

            var errors = (await JsonAsync(resp)).GetProperty("errors");
            if (!errors.EnumerateObject().Any(p => p.Name.Equals(field, StringComparison.OrdinalIgnoreCase)))
            {
                failures.Add($"{name}: no error on '{field}' ({errors})");
            }
        }

        Assert.Empty(failures);
        Assert.Equal(before, await WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Given_ExistingEmail_When_CreatingUser_Then_409_EmailAlreadyExists_CaseInsensitive()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (existing, _) = await SeedAndLoginAsync("Existing", "dup", RoleNames.Owner);

        var same = await PostJsonAsync($"{Base}/users", new { fullName = "Dup", email = existing.Email, role = RoleNames.Executor }, adminToken);
        await AssertProblemAsync(same, 409, "EMAIL_ALREADY_EXISTS");

        var upper = await PostJsonAsync($"{Base}/users", new { fullName = "Dup", email = existing.Email.ToUpperInvariant(), role = RoleNames.Executor }, adminToken);
        await AssertProblemAsync(upper, 409, "EMAIL_ALREADY_EXISTS");

        Assert.Empty(await AuditsAsync(AuditActions.AdminUserCreated));
    }

    [Fact]
    public async Task Given_ActorFieldsInBody_When_CreatingUser_Then_ActorComesFromJwt()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (other, _) = await SeedAndLoginAsync("Other", "other", RoleNames.Owner);

        var resp = await PostJsonAsync($"{Base}/users", new
        {
            fullName = "Spoof",
            email = NewEmail("spoof"),
            role = RoleNames.Executor,
            userId = other.UserId,
            actorUserId = other.UserId,
            verifiedBy = other.UserId,
            profile = new { maxActiveCases = 3, verifiedBy = other.UserId },
        }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.Created);
        var body = await JsonAsync(resp);
        Assert.NotEqual(other.UserId, body.GetProperty("userId").GetInt32());
        Assert.Equal(admin.UserId, body.GetProperty("professionalProfile").GetProperty("verifiedBy").GetInt32());
        Assert.Equal(admin.UserId, Assert.Single(await AuditsAsync(AuditActions.AdminUserCreated)).UserId);
    }

    // ------------------------------------------------------------- get/list

    [Fact]
    public async Task Given_Admin_When_GettingUser_Then_DetailWithoutSecrets_And404ForUnknown()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (owner, _) = await SeedAndLoginAsync("Some Owner", "owner", RoleNames.Owner);

        var resp = await GetAsync($"{Base}/users/{owner.UserId}", adminToken);
        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var raw = await resp.Content.ReadAsStringAsync();
        var body = await JsonAsync(resp);
        Assert.Equal(owner.UserId, body.GetProperty("userId").GetInt32());
        Assert.Equal(owner.Email, Str(body, "email"));
        Assert.True(body.GetProperty("hasPassword").GetBoolean());
        Assert.False(body.GetProperty("twoFactorEnabled").GetBoolean());
        Assert.DoesNotContain("passwordHash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("securityStamp", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PBKDF2", raw, StringComparison.OrdinalIgnoreCase);

        await AssertProblemAsync(await GetAsync($"{Base}/users/999999", adminToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_ManyUsers_When_ListingWithPagingAndFilters_Then_ResultsMatch()
    {
        var (_, adminToken) = await SeedAdminAsync();
        for (var i = 0; i < 3; i++)
        {
            await SeedAndLoginAsync($"Alpha Exec {i}", "alphaexec", RoleNames.Executor);
        }

        await SeedAndLoginAsync("Zed Owner", "zedowner", RoleNames.Owner);
        var (locked, _) = await SeedAndLoginAsync("Locked Verifier", "lockedver", RoleNames.LegalVerifier);
        await WithDbAsync(async db =>
        {
            var u = await db.Users.SingleAsync(x => x.UserId == locked.UserId);
            u.Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        // paging: 1 admin + 3 exec + 1 owner + 1 verifier = 6
        var page1 = await JsonAsync(await GetAsync($"{Base}/users?page=1&pageSize=4", adminToken));
        Assert.Equal(6, page1.GetProperty("totalCount").GetInt32());
        Assert.Equal(4, page1.GetProperty("items").GetArrayLength());
        var page2 = await JsonAsync(await GetAsync($"{Base}/users?page=2&pageSize=4", adminToken));
        Assert.Equal(2, page2.GetProperty("items").GetArrayLength());
        var ids = page1.GetProperty("items").EnumerateArray().Concat(page2.GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("userId").GetInt32()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        // role filter (case-insensitive)
        var execs = await JsonAsync(await GetAsync($"{Base}/users?role=executor", adminToken));
        Assert.Equal(3, execs.GetProperty("totalCount").GetInt32());
        Assert.All(execs.GetProperty("items").EnumerateArray(), i =>
            Assert.Contains(RoleNames.Executor, i.GetProperty("roles").EnumerateArray().Select(r => r.GetString())));

        // status filter
        var lockedList = await JsonAsync(await GetAsync($"{Base}/users?status=Locked", adminToken));
        Assert.Equal(1, lockedList.GetProperty("totalCount").GetInt32());
        Assert.Equal(locked.UserId, lockedList.GetProperty("items")[0].GetProperty("userId").GetInt32());

        // search by name (case-insensitive) and by email
        var byName = await JsonAsync(await GetAsync($"{Base}/users?search=ALPHA", adminToken));
        Assert.Equal(3, byName.GetProperty("totalCount").GetInt32());
        var byEmail = await JsonAsync(await GetAsync($"{Base}/users?search={Uri.EscapeDataString(locked.Email)}", adminToken));
        Assert.Equal(1, byEmail.GetProperty("totalCount").GetInt32());

        // LIKE wildcards are escaped
        var percent = await JsonAsync(await GetAsync($"{Base}/users?search=%25", adminToken));
        Assert.Equal(0, percent.GetProperty("totalCount").GetInt32());
        var underscore = await JsonAsync(await GetAsync($"{Base}/users?search=_", adminToken));
        Assert.Equal(0, underscore.GetProperty("totalCount").GetInt32());

        // combined
        var combined = await JsonAsync(await GetAsync($"{Base}/users?role=LegalVerifier&status=Locked", adminToken));
        Assert.Equal(1, combined.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Given_InvalidListQuery_When_Listing_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var failures = new List<string>();
        foreach (var query in new[] { "role=Staff", "status=NotAStatus", "status=1", "page=0", "pageSize=0", "pageSize=101", "page=abc" })
        {
            var resp = await GetAsync($"{Base}/users?{query}", adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{query} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    // ----------------------------------------------------------------- roles

    [Fact]
    public async Task Given_Admin_When_ChangingRoles_Then_RolesReplaced_OldSessionRevoked_AndAudited()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, targetToken) = await SeedAndLoginAsync("Target", "target", RoleNames.Owner);

        var resp = await PutJsonAsync($"{Base}/users/{target.UserId}/roles", new { roles = new[] { "executor", "Owner", "owner" } }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var roles = (await JsonAsync(resp)).GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).OrderBy(r => r).ToArray();
        Assert.Equal([RoleNames.Executor, RoleNames.Owner], roles);

        // Old token carries an outdated security stamp -> rejected (sessions revoked).
        await AssertProblemAsync(await GetAsync("/api/v1/executor/assignments", targetToken), 401, "UNAUTHENTICATED");

        // After re-login the new role is effective.
        var fresh = await LoginTokenAsync(target.Email);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/executor/assignments", fresh)).StatusCode);

        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminRolesChanged));
        Assert.Equal(admin.UserId, audit.UserId);
        Assert.Equal(target.UserId, audit.EntityId);
    }

    [Fact]
    public async Task Given_InvalidRolePayload_When_ChangingRoles_Then_400_AndRolesUnchanged()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Executor);

        var payloads = new object[]
        {
            new { roles = new[] { "Staff" } },
            new { roles = new[] { RoleNames.Executor, "Superuser" } },
            new { roles = Array.Empty<string>() },
            new { roles = new[] { "" } },
            new { roles = (string[]?)null },
        };

        var failures = new List<string>();
        foreach (var payload in payloads)
        {
            var resp = await PutJsonAsync($"{Base}/users/{target.UserId}/roles", payload, adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{System.Text.Json.JsonSerializer.Serialize(payload)} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
        var roles = await WithDbAsync(db => db.Users.Where(u => u.UserId == target.UserId).SelectMany(u => u.Roles.Select(r => r.RoleName)).ToListAsync());
        Assert.Equal([RoleNames.Executor], roles);
        Assert.Empty(await AuditsAsync(AuditActions.AdminRolesChanged));
    }

    [Fact]
    public async Task Given_Admin_When_RemovingOwnAdminRole_Then_422_AndStillAdmin()
    {
        var (admin, adminToken) = await SeedAdminAsync();

        var resp = await PutJsonAsync($"{Base}/users/{admin.UserId}/roles", new { roles = new[] { RoleNames.Owner } }, adminToken);

        await AssertProblemAsync(resp, 422, "CANNOT_REMOVE_OWN_ADMIN_ROLE");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Base}/stats", adminToken)).StatusCode);
    }

    [Fact]
    public async Task Given_UnknownUser_When_ChangingRolesLockingOrProfile_Then_404()
    {
        var (_, adminToken) = await SeedAdminAsync();

        await AssertProblemAsync(await PutJsonAsync($"{Base}/users/999999/roles", new { roles = new[] { RoleNames.Owner } }, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/users/999999/lock", new { reason = "x" }, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/users/999999/unlock", null, adminToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PutJsonAsync($"{Base}/users/999999/professional-profile", new { maxActiveCases = 3, isAcceptingCases = true }, adminToken), 404, "NOT_FOUND");
    }

    // ------------------------------------------------------------ lock/unlock

    [Fact]
    public async Task Given_Admin_When_LockingUser_Then_LoginRefreshAndExistingTokenAreRejected_AndAudited()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, targetToken) = await SeedAndLoginAsync("Target", "target", RoleNames.Owner);

        var resp = await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "Suspicious activity" }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal("Locked", Str(await JsonAsync(resp), "status"));

        await AssertProblemAsync(await GetAsync("/api/v1/vaults", targetToken), 401, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostJsonAsync("/api/v1/auth/login", new { email = target.Email, password = DefaultPassword })).StatusCode);

        var activeSessions = await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == target.UserId && t.RevokedAt == null));
        Assert.Equal(0, activeSessions);

        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminUserLocked));
        Assert.Equal(admin.UserId, audit.UserId);
        Assert.Equal(target.UserId, audit.EntityId);

        var stats = await JsonAsync(await GetAsync($"{Base}/stats", adminToken));
        Assert.Equal(1, stats.GetProperty("lockedUsers").GetInt32());
    }

    [Fact]
    public async Task Given_LockedUser_When_Unlocking_Then_CanLoginAgain_AndLockoutCounterReset()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Owner);
        await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "temp" }, adminToken);
        await WithDbAsync(async db =>
        {
            var auth = await db.Authentications.SingleAsync(a => a.UserId == target.UserId);
            auth.FailedLoginCount = 5;
            auth.LockedUntil = Time.GetUtcNow().UtcDateTime.AddHours(1);
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostJsonAsync("/api/v1/auth/login", new { email = target.Email, password = DefaultPassword })).StatusCode);

        var resp = await PostJsonAsync($"{Base}/users/{target.UserId}/unlock", null, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.Equal("Active", Str(await JsonAsync(resp), "status"));
        Assert.NotEmpty(await LoginTokenAsync(target.Email));
        var auth2 = await WithDbAsync(db => db.Authentications.AsNoTracking().SingleAsync(a => a.UserId == target.UserId));
        Assert.Equal(0, auth2.FailedLoginCount);
        Assert.Null(auth2.LockedUntil);
        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminUserUnlocked));
        Assert.Equal(admin.UserId, audit.UserId);
    }

    [Fact]
    public async Task Given_Admin_When_LockingWithInvalidInput_Then_400_Or_422_AndNothingChanges()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Owner);

        await AssertValidationAsync(await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "" }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "   " }, adminToken), "reason");
        await AssertValidationAsync(await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = new string('r', 501) }, adminToken), "reason");
        await AssertProblemAsync(await PostJsonAsync($"{Base}/users/{admin.UserId}/lock", new { reason = "self" }, adminToken), 422, "CANNOT_LOCK_SELF");

        Assert.Equal(UserStatus.Active, await WithDbAsync(db => db.Users.Where(u => u.UserId == target.UserId).Select(u => u.Status).SingleAsync()));
        Assert.Empty(await AuditsAsync(AuditActions.AdminUserLocked));
    }

    [Fact]
    public async Task Given_AlreadyLockedUser_When_LockingAgain_Then_Idempotent200()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (target, _) = await SeedAndLoginAsync("Target", "target", RoleNames.Owner);

        await AssertStatusAsync(await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "one" }, adminToken), HttpStatusCode.OK);
        var second = await PostJsonAsync($"{Base}/users/{target.UserId}/lock", new { reason = "two" }, adminToken);

        await AssertStatusAsync(second, HttpStatusCode.OK);
        Assert.Equal("Locked", Str(await JsonAsync(second), "status"));
    }

    [Fact]
    public async Task Given_ActiveUser_When_Deleting_Then_DisabledSessionsRevoked_Idempotent_AndSelfRejected()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (target, targetToken) = await SeedAndLoginAsync("Deleted User", "deleted", RoleNames.Executor);

        var resp = await DeleteAsync($"{Base}/users/{target.UserId}", adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.NoContent);

        var detail = await JsonAsync(await GetAsync($"{Base}/users/{target.UserId}", adminToken));
        Assert.Equal("Disabled", Str(detail, "status"));

        await AssertProblemAsync(await GetAsync("/api/v1/vaults", targetToken), 401, "UNAUTHENTICATED");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostJsonAsync("/api/v1/auth/login", new { email = target.Email, password = DefaultPassword })).StatusCode);

        var activeSessions = await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == target.UserId && t.RevokedAt == null));
        Assert.Equal(0, activeSessions);

        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminUserDeleted));
        Assert.Equal(admin.UserId, audit.UserId);
        Assert.Equal(target.UserId, audit.EntityId);

        // Idempotent repeat returns 204 without adding another audit record.
        await AssertStatusAsync(await DeleteAsync($"{Base}/users/{target.UserId}", adminToken), HttpStatusCode.NoContent);
        Assert.Single(await AuditsAsync(AuditActions.AdminUserDeleted));

        await AssertProblemAsync(await DeleteAsync($"{Base}/users/{admin.UserId}", adminToken), 422, "CANNOT_DELETE_SELF");
        await AssertProblemAsync(await DeleteAsync($"{Base}/users/999999999", adminToken), 404, "NOT_FOUND");
    }

    [Fact]
    public async Task Given_PendingVerificationUser_When_Unlocking_Then_AccountMustNotBecomeActive()
    {
        // Unlock is meant to lift an admin lock. It must not let an admin (even by mistake) activate an account whose
        // email was never verified: that would bypass the verification step.
        var (_, adminToken) = await SeedAdminAsync();
        var (pending, _) = await SeedAndLoginAsync("Pending", "pending", RoleNames.Owner);
        await WithDbAsync(async db =>
        {
            var u = await db.Users.SingleAsync(x => x.UserId == pending.UserId);
            u.Status = UserStatus.PendingVerification;
            await db.SaveChangesAsync();
        });

        var resp = await PostJsonAsync($"{Base}/users/{pending.UserId}/unlock", null, adminToken);

        var status = await WithDbAsync(db => db.Users.Where(u => u.UserId == pending.UserId).Select(u => u.Status).SingleAsync());
        Assert.True(
            status == UserStatus.PendingVerification || resp.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            $"Unlock turned a PendingVerification account into {status} (HTTP {(int)resp.StatusCode}).");
    }

    // ---------------------------------------------------- professional profile

    [Fact]
    public async Task Given_Executor_When_AdminUpdatesProfile_Then_Persisted_Audited_AndAffectsEligibility()
    {
        var (admin, adminToken) = await SeedAdminAsync();
        var (exec, _) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);

        var resp = await PutJsonAsync($"{Base}/users/{exec.UserId}/professional-profile", new
        {
            maxActiveCases = 12,
            isAcceptingCases = false,
            licenseNumber = "  LIC-77  ",
            organization = "Law Firm",
        }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        var body = await JsonAsync(resp);
        Assert.Equal("Executor", Str(body, "professionType"));
        Assert.Equal(12, body.GetProperty("maxActiveCases").GetInt32());
        Assert.False(body.GetProperty("isAcceptingCases").GetBoolean());
        Assert.Equal("LIC-77", Str(body, "licenseNumber"));
        Assert.Equal(admin.UserId, body.GetProperty("verifiedBy").GetInt32());

        var stored = await WithDbAsync(db => db.ProfessionalProfiles.AsNoTracking().SingleAsync(p => p.UserId == exec.UserId));
        Assert.Equal(12, stored.MaxActiveCases);
        Assert.False(stored.IsAcceptingCases);

        var detail = await JsonAsync(await GetAsync($"{Base}/users/{exec.UserId}", adminToken));
        Assert.Equal(12, detail.GetProperty("professionalProfile").GetProperty("maxActiveCases").GetInt32());

        var audit = Assert.Single(await AuditsAsync(AuditActions.AdminProfessionalProfileUpdated));
        Assert.Equal(exec.UserId, audit.EntityId);
    }

    [Fact]
    public async Task Given_InvalidProfile_When_Updating_Then_400()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (exec, _) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);

        var bodies = new object[]
        {
            new { maxActiveCases = 0, isAcceptingCases = true },
            new { maxActiveCases = 101, isAcceptingCases = true },
            new { maxActiveCases = 5, isAcceptingCases = true, licenseNumber = new string('l', 101) },
            new { maxActiveCases = 5, isAcceptingCases = true, organization = new string('o', 151) },
        };

        var failures = new List<string>();
        foreach (var body in bodies)
        {
            var resp = await PutJsonAsync($"{Base}/users/{exec.UserId}/professional-profile", body, adminToken);
            if (resp.StatusCode != HttpStatusCode.BadRequest)
            {
                failures.Add($"{System.Text.Json.JsonSerializer.Serialize(body)} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
        Assert.Empty(await AuditsAsync(AuditActions.AdminProfessionalProfileUpdated));
    }

    [Fact]
    public async Task Given_NonProfessionalUser_When_UpdatingProfile_Then_422_InvalidProfessionalRole()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (owner, _) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);

        var resp = await PutJsonAsync($"{Base}/users/{owner.UserId}/professional-profile", new { maxActiveCases = 3, isAcceptingCases = true }, adminToken);

        await AssertProblemAsync(resp, 422, "INVALID_PROFESSIONAL_ROLE");
        Assert.False(await WithDbAsync(db => db.ProfessionalProfiles.AnyAsync(p => p.UserId == owner.UserId)));
    }

    [Fact]
    public async Task Given_ExecutorWithoutProfile_When_AdminUpdatesProfile_Then_ProfileCreated()
    {
        var (_, adminToken) = await SeedAdminAsync();
        var (exec, _) = await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor);
        Assert.False(await WithDbAsync(db => db.ProfessionalProfiles.AnyAsync(p => p.UserId == exec.UserId)));

        var resp = await PutJsonAsync($"{Base}/users/{exec.UserId}/professional-profile", new { maxActiveCases = 2, isAcceptingCases = true }, adminToken);

        await AssertStatusAsync(resp, HttpStatusCode.OK);
        Assert.True(await WithDbAsync(db => db.ProfessionalProfiles.AnyAsync(p => p.UserId == exec.UserId)));
    }
}
