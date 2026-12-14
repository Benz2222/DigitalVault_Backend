using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Invitations;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>Executor invitation by email: owner side, recipient side, and how it interacts with the rest of the workflow.</summary>
public sealed partial class InvitationIntegrationTests : HandoverIntegrationTestBase
{
    [GeneratedRegex(@"token=([A-Za-z0-9_\-]+)")]
    private static partial Regex TokenPattern();

    private static string InvitesUrl(int vaultId) => $"/api/v1/vaults/{vaultId}/executor-invitations";

    /// <summary>The token is only in the email link: read it from the newest mail to the address.</summary>
    private string TokenFromMail(string email)
    {
        var mail = Mail.Sent.Last(m => string.Equals(m.ToAddress, email, StringComparison.OrdinalIgnoreCase));
        var match = TokenPattern().Match(mail.TextBody);
        Assert.True(match.Success, "the invitation mail must contain the link with the token");
        return match.Groups[1].Value;
    }

    private async Task<(User Owner, string OwnerToken, Vault Vault, User Beneficiary, string BeneficiaryToken)> OwnerWithVaultAsync(string prefix = "owner")
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Owner", prefix, RoleNames.Owner);
        var (ben, benToken) = await SeedAndLoginAsync("Ben", prefix + "ben", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "Family Vault", [(ben.UserId, 100m)]);
        return (owner, ownerToken, vault, ben, benToken);
    }

    private async Task<JsonElement> InviteOkAsync(int vaultId, string email, string ownerToken)
    {
        var response = await PostJsonAsync(InvitesUrl(vaultId), new { email }, ownerToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private async Task RunMonitorAsync()
    {
        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
    }

    // ---------------------------------------------------------------- happy path

    [Fact]
    public async Task Invite_ThenAccept_ByOrdinaryOwnerRoleUser_GivesExecutorRole_AndSameTokenWorksOnExecutorEndpoints()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Plain User", "plain", RoleNames.Owner);

        var created = await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken);
        Assert.Equal("Pending", created.GetProperty("status").GetString());
        Assert.Equal(invitee.Email, created.GetProperty("email").GetString());
        Assert.False(created.TryGetProperty("token", out _));
        Assert.False(created.TryGetProperty("tokenHash", out _));

        // Before accepting the person is not an Executor.
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/api/v1/executor/assignments", inviteeToken)).StatusCode);

        var mine = await JsonAsync(await GetAsync("/api/v1/invitations", inviteeToken));
        var item = Assert.Single(mine.EnumerateArray());
        Assert.Equal("Executor", item.GetProperty("type").GetString());
        Assert.Equal("Nguyen Owner", item.GetProperty("ownerName").GetString());
        Assert.Equal("Family Vault", item.GetProperty("vaultName").GetString());
        var invitationId = item.GetProperty("id").GetInt32();

        var accept = await PostJsonAsync($"/api/v1/invitations/{invitationId}/accept", null, inviteeToken);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        var accepted = await JsonAsync(accept);
        Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
        Assert.Equal(vault.VaultId, accepted.GetProperty("vaultId").GetInt32());
        var assignmentId = accepted.GetProperty("executorAssignmentId").GetInt32();

        // Same access token, no re-login: the role is read from the database on every request.
        var assignments = await GetAsync("/api/v1/executor/assignments", inviteeToken);
        Assert.Equal(HttpStatusCode.OK, assignments.StatusCode);
        var list = await JsonAsync(assignments);
        Assert.Equal(assignmentId, list.GetProperty("items")[0].GetProperty("assignmentId").GetInt32());
        Assert.Equal("Active", list.GetProperty("items")[0].GetProperty("status").GetString());

        await WithDbAsync(async db =>
        {
            var user = await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == invitee.UserId);
            Assert.Contains(user.Roles, r => r.RoleName == RoleNames.Executor);
            Assert.Contains(user.Roles, r => r.RoleName == RoleNames.Owner);
            var a = await db.ExecutorAssignments.SingleAsync(x => x.ExecutorAssignmentId == assignmentId);
            Assert.Equal(ExecutorAssignmentStatus.Active, a.Status);
            Assert.Equal(ExecutorAssignmentMethod.OwnerNominated, a.AssignmentMethod);
            Assert.Equal(owner.UserId, a.AssignedByUserId);
            Assert.NotNull(a.RespondedAt);
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "Invitation.Accepted" && l.UserId == invitee.UserId));
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "ExecutorInvitationAccepted"));
        });

        var executor = await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken));
        Assert.Equal(assignmentId, executor.GetProperty("current").GetProperty("assignmentId").GetInt32());
        Assert.Equal(JsonValueKind.Null, executor.GetProperty("pendingInvitation").ValueKind);
        Assert.Equal("Accepted", executor.GetProperty("latestInvitation").GetProperty("status").GetString());

        // Once accepted it can't be answered again.
        await AssertProblemAsync(
            await PostJsonAsync($"/api/v1/invitations/{invitationId}/accept", null, inviteeToken), 409, "INVITATION_INVALID_STATE");
    }

    [Fact]
    public async Task Invite_UnregisteredEmail_ThenRegisterAndAccept()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var email = NewEmail("newbie").ToLowerInvariant();

        await InviteOkAsync(vault.VaultId, email, ownerToken);
        var token = TokenFromMail(email);

        // The landing page can show the invitation before any account exists; the email is masked.
        var lookup = await PostJsonAsync("/api/v1/invitations/lookup", new { token });
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var shown = await JsonAsync(lookup);
        Assert.Equal("Family Vault", shown.GetProperty("vaultName").GetString());
        Assert.Equal("Pending", shown.GetProperty("status").GetString());
        Assert.DoesNotContain(email, shown.GetRawText());
        Assert.Contains("*", shown.GetProperty("maskedEmail").GetString());
        var invitationId = shown.GetProperty("id").GetInt32();

        var register = await PostJsonAsync("/api/v1/auth/register", new { fullName = "New Person", email, password = DefaultPassword });
        Assert.True(register.IsSuccessStatusCode, await register.Content.ReadAsStringAsync());
        var verify = await PostJsonAsync("/api/v1/auth/verify-email", new { email, code = Mail.LastCodeFor(email) });
        Assert.True(verify.IsSuccessStatusCode, await verify.Content.ReadAsStringAsync());
        var userToken = await LoginTokenAsync(email);

        Assert.Equal(invitationId, (await JsonAsync(await GetAsync("/api/v1/invitations", userToken))).EnumerateArray().Single().GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{invitationId}/accept", null, userToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/api/v1/executor/assignments", userToken)).StatusCode);
    }

    [Fact]
    public async Task Invite_SameAnswerForKnownAndUnknownEmail_TokenNeverStored_AndOnlyActiveUsersGetInAppNotice()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (known, _) = await SeedAndLoginAsync("Known", "known", RoleNames.Owner);
        var unknown = NewEmail("ghost").ToLowerInvariant();

        var a = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = known.Email }, ownerToken);
        var b = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = unknown }, ownerToken);
        Assert.Equal(a.StatusCode, b.StatusCode);
        Assert.Equal(
            (await JsonAsync(a)).EnumerateObject().Select(p => p.Name).OrderBy(x => x),
            (await JsonAsync(b)).EnumerateObject().Select(p => p.Name).OrderBy(x => x));

        var tokenForKnown = TokenFromMail(known.Email);
        var tokenForUnknown = TokenFromMail(unknown);
        await WithDbAsync(async db =>
        {
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == known.UserId && n.Type == "ExecutorInvitation"));
            Assert.DoesNotContain(await db.Notifications.Select(n => n.Message).ToListAsync(), m => m.Contains(tokenForKnown) || m.Contains(tokenForUnknown));
            var audits = await db.AuditLogs.Select(l => (l.Details ?? "") + l.Action + l.EntityType).ToListAsync();
            Assert.DoesNotContain(audits, x => x.Contains(tokenForKnown) || x.Contains(tokenForUnknown));
            Assert.Equal(2, await db.AuditLogs.CountAsync(l => l.Action == "Invitation.Created" && l.UserId == owner.UserId));
            var hashes = await db.Invitations.Select(i => i.TokenHash).ToListAsync();
            Assert.DoesNotContain(hashes, h => h == tokenForKnown || h == tokenForUnknown);
        });
    }

    // ---------------------------------------------------------------- owner side validation

    [Fact]
    public async Task Invite_ValidationAuthorizationAndOwnerRules()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (_, otherOwnerToken) = await SeedAndLoginAsync("Other", "other", RoleNames.Owner);
        var (_, executorOnlyToken) = await SeedAndLoginAsync("Exec", "execonly", RoleNames.Executor);

        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = "not-an-email" }, ownerToken), 400, "VALIDATION_FAILED");
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = owner.Email }, ownerToken), 422, "CANNOT_INVITE_SELF");
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = owner.Email.ToUpperInvariant() }, ownerToken), 422, "CANNOT_INVITE_SELF");

        // another owner's vault -> 404; a user without the Owner role -> 403; anonymous -> 401
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("x") }, otherOwnerToken), 404, "NOT_FOUND");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("x") }, executorOnlyToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("x") })).StatusCode);

        // an open executor assignment blocks the invitation until the owner revokes it
        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = pro.UserId }, ownerToken)).StatusCode);
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("y") }, ownerToken), 409, "EXECUTOR_ALREADY_ASSIGNED");
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken)).StatusCode);
        await InviteOkAsync(vault.VaultId, NewEmail("y"), ownerToken);
    }

    [Fact]
    public async Task Invite_WhileHandoverIsOpen_Returns409()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        await WithDbAsync(async db =>
        {
            var v = await db.DigitalVaults.SingleAsync(x => x.VaultId == vault.VaultId);
            v.Status = VaultStatus.UnderHandover;
            await db.SaveChangesAsync();
        });

        var response = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("z") }, ownerToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---------------------------------------------------------------- replace / revoke / expire

    [Fact]
    public async Task Invite_AgainReplacesThePendingOne()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (first, firstToken) = await SeedAndLoginAsync("First", "first", RoleNames.Owner);
        var (second, secondToken) = await SeedAndLoginAsync("Second", "second", RoleNames.Owner);

        var one = await InviteOkAsync(vault.VaultId, first.Email, ownerToken);
        var two = await InviteOkAsync(vault.VaultId, second.Email, ownerToken);

        await WithDbAsync(async db =>
        {
            var rows = await db.Invitations.Where(i => i.VaultId == vault.VaultId).OrderBy(i => i.InvitationId).ToListAsync();
            Assert.Equal([InvitationStatus.Revoked, InvitationStatus.Pending], rows.Select(r => r.Status));
            Assert.NotEqual(rows[0].TokenHash, rows[1].TokenHash);
        });

        await AssertProblemAsync(
            await PostJsonAsync($"/api/v1/invitations/{one.GetProperty("id").GetInt32()}/accept", null, firstToken), 409, "INVITATION_INVALID_STATE");
        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/invitations/{two.GetProperty("id").GetInt32()}/accept", null, secondToken)).StatusCode);
        Assert.Empty((await JsonAsync(await GetAsync("/api/v1/invitations", firstToken))).EnumerateArray());
    }

    [Fact]
    public async Task Revoke_OnlyPending_OwnerScoped_AndReInviteAfterRevokeWorks()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (_, otherToken, otherVault, _, _) = await OwnerWithVaultAsync("other");
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Invitee", "invitee", RoleNames.Owner);

        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        // Not the caller's vault -> 404; the invitation id addressed through a different vault -> 404.
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", otherToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(otherVault.VaultId)}/{id}", otherToken), 404, "NOT_FOUND");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", ownerToken)).StatusCode);
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", ownerToken), 409, "INVITATION_INVALID_STATE");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "INVITATION_INVALID_STATE");
        Assert.Empty((await JsonAsync(await GetAsync("/api/v1/invitations", inviteeToken))).EnumerateArray());

        // The owner may invite the same person again, and this time it can be accepted.
        Time.Advance(TimeSpan.FromSeconds(InvitationService.CooldownSeconds + 1)); // same address again: wait out the cooldown
        var again = await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken);
        Assert.Equal(HttpStatusCode.OK,
            (await PostJsonAsync($"/api/v1/invitations/{again.GetProperty("id").GetInt32()}/accept", null, inviteeToken)).StatusCode);
    }

    [Fact]
    public async Task Expired_CannotBeAccepted_ShowsExpiredToOwner_AndTheJobMarksItAndNotifiesTheOwner()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, _) = await SeedAndLoginAsync("Late", "late", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        Time.Advance(TimeSpan.FromDays(8));
        var inviteeToken = await LoginTokenAsync(invitee.Email);
        ownerToken = await LoginTokenAsync(owner.Email);

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "INVITATION_EXPIRED");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, inviteeToken), 409, "INVITATION_EXPIRED");
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", ownerToken), 409, "INVITATION_INVALID_STATE");

        // Even before the job runs the owner sees Expired, and no Pending invitation.
        var before = await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("pendingInvitation").ValueKind);
        Assert.Equal("Expired", before.GetProperty("latestInvitation").GetProperty("status").GetString());

        using (var scope = Factory.Services.CreateScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IInvitationService>().ProcessExpiredAsync());
        }

        await WithDbAsync(async db =>
        {
            Assert.Equal(InvitationStatus.Expired, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status);
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "ExecutorInvitationExpired"));
        });

        // An expired invitation no longer blocks a new one.
        await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken);
    }

    // ---------------------------------------------------------------- recipient side

    [Fact]
    public async Task AnotherUser_CannotAcceptOrDeclineSomeoneElsesInvitation_404_AndLookupValidation()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, _) = await SeedAndLoginAsync("Invitee", "invitee", RoleNames.Owner);
        var (_, strangerToken) = await SeedAndLoginAsync("Stranger", "stranger", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, strangerToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, strangerToken), 404, "NOT_FOUND");
        Assert.Empty((await JsonAsync(await GetAsync("/api/v1/invitations", strangerToken))).EnumerateArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync($"/api/v1/invitations/{id}/accept")).StatusCode);

        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = "does-not-exist" }), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = "" }), 400, "VALIDATION_FAILED");
        await WithDbAsync(async db => Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status));
    }

    [Fact]
    public async Task Decline_MarksDeclined_NotifiesOwner_AndOwnerSeesItAsLatest()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Invitee", "invitee", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        var decline = await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, inviteeToken);

        Assert.Equal(HttpStatusCode.OK, decline.StatusCode);
        Assert.Equal("Declined", (await JsonAsync(decline)).GetProperty("status").GetString());
        var view = await JsonAsync(await GetAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("pendingInvitation").ValueKind);
        Assert.Equal("Declined", view.GetProperty("latestInvitation").GetProperty("status").GetString());
        await WithDbAsync(async db =>
        {
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "ExecutorInvitationDeclined"));
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "Invitation.Declined" && l.UserId == invitee.UserId));
            Assert.False(await db.ExecutorAssignments.AnyAsync(a => a.VaultId == vault.VaultId));
        });
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "INVITATION_INVALID_STATE");
    }

    [Fact]
    public async Task Accept_NotEligible_BeneficiaryOfTheVault_Admin_LegalVerifier_Return422()
    {
        var (_, ownerToken, vault, beneficiary, beneficiaryToken) = await OwnerWithVaultAsync();
        var (admin, adminToken) = await SeedAndLoginAsync("Adm", "adm", RoleNames.Admin);
        var (verifier, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);

        foreach (var (email, token) in new[] { (beneficiary.Email, beneficiaryToken), (admin.Email, adminToken), (verifier.Email, verifierToken) })
        {
            // Not rejected when inviting (the answer must not reveal eligibility), only on accept.
            var id = (await InviteOkAsync(vault.VaultId, email, ownerToken)).GetProperty("id").GetInt32();
            await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, token), 422, "EXECUTOR_NOT_ELIGIBLE");
            await WithDbAsync(async db =>
            {
                Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status);
                Assert.False(await db.ExecutorAssignments.AnyAsync(a => a.VaultId == vault.VaultId));
            });
        }
    }

    [Fact]
    public async Task Accept_UserWithOlderEndedAssignmentOnTheSameVault_StillWorks()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Returning", "returning");
        await WithDbAsync(async db =>
        {
            db.ExecutorAssignments.Add(new ExecutorAssignment
            {
                VaultId = vault.VaultId,
                ExecutorId = invitee.UserId,
                Status = ExecutorAssignmentStatus.Revoked,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                AssignedAt = Time.GetUtcNow().UtcDateTime.AddDays(-30),
                EndedAt = Time.GetUtcNow().UtcDateTime.AddDays(-20),
            });
            await db.SaveChangesAsync();
        });

        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).StatusCode);
    }

    [Fact]
    public async Task Accept_WhenAnotherOpenAssignmentAppearedMeanwhile_Returns409()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Slow", "slow", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();
        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        await WithDbAsync(async db =>
        {
            db.ExecutorAssignments.Add(new ExecutorAssignment
            {
                VaultId = vault.VaultId,
                ExecutorId = pro.UserId,
                Status = ExecutorAssignmentStatus.Active,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                AssignedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "EXECUTOR_ALREADY_ASSIGNED");
    }

    // ---------------------------------------------------------------- interactions

    [Fact]
    public async Task NominatingAProfessional_RevokesThePendingInvitation()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Invitee", "invitee", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = pro.UserId }, ownerToken)).StatusCode);

        await WithDbAsync(async db => Assert.Equal(InvitationStatus.Revoked, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status));
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "INVITATION_INVALID_STATE");
    }

    [Fact]
    public async Task DeletingTheVault_RevokesThePendingInvitation()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, _) = await SeedAndLoginAsync("Invitee", "invitee", RoleNames.Owner);
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();

        var delete = await DeleteAsync($"/api/v1/vaults/{vault.VaultId}", ownerToken);
        Assert.True(delete.IsSuccessStatusCode, await delete.Content.ReadAsStringAsync());

        await WithDbAsync(async db => Assert.Equal(InvitationStatus.Revoked, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status));
    }

    [Fact]
    public async Task InvitedExecutorWithoutProfile_ProofOfLifeCase_StaysAssigned_AndTheExecutorAcceptsIt()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Invited", "invited");
        // an older ended assignment on the same vault must not block the re-checks either
        await WithDbAsync(async db =>
        {
            db.ExecutorAssignments.Add(new ExecutorAssignment
            {
                VaultId = vault.VaultId,
                ExecutorId = invitee.UserId,
                Status = ExecutorAssignmentStatus.Declined,
                AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
                AssignedAt = Time.GetUtcNow().UtcDateTime.AddDays(-30),
                EndedAt = Time.GetUtcNow().UtcDateTime.AddDays(-29),
            });
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);

        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(121));
        await RunMonitorAsync();

        var caseRow = await WithDbAsync(db => db.HandoverRequests.SingleAsync(r => r.VaultId == vault.VaultId));
        Assert.Equal(HandoverRequestStatus.Pending_Executor, caseRow.Status);
        Assert.Equal(invitee.UserId, caseRow.ExecutorId); // kept: no verified profile needed for the existing holder
        Assert.Equal(1, await WithDbAsync(db => db.ExecutorAssignments.CountAsync(a => a.ExecutorId == invitee.UserId && a.Status == ExecutorAssignmentStatus.Active)));

        inviteeToken = await LoginTokenAsync(invitee.Email);
        var acceptCase = await PostJsonAsync($"/api/v1/executor/cases/{caseRow.RequestId}/accept", null, inviteeToken);
        Assert.Equal(HttpStatusCode.OK, acceptCase.StatusCode);
    }

    [Fact]
    public async Task InvitedExecutorWithoutProfile_CanOpenACase()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Invited", "invited2");
        var id = (await InviteOkAsync(vault.VaultId, invitee.Email, ownerToken)).GetProperty("id").GetInt32();
        var accepted = await JsonAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken));

        var open = await PostJsonAsync(
            $"/api/v1/executor/assignments/{accepted.GetProperty("executorAssignmentId").GetInt32()}/handover-cases", null, inviteeToken);

        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
    }

    [Fact]
    public async Task ProofOfLifeTrigger_RevokesPendingInvitation_AndFallsBackToRandomVerifiedProfessional()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);
        var pendingId = (await InviteOkAsync(vault.VaultId, NewEmail("pending"), ownerToken)).GetProperty("id").GetInt32();

        Time.Advance(TimeSpan.FromDays(121));
        await RunMonitorAsync();

        await WithDbAsync(async db =>
        {
            Assert.Equal(InvitationStatus.Revoked, (await db.Invitations.SingleAsync(i => i.InvitationId == pendingId)).Status);
            var req = await db.HandoverRequests.SingleAsync(r => r.VaultId == vault.VaultId);
            Assert.Equal(pro.UserId, req.ExecutorId);
        });
    }

    // ---------------------------------------------------------------- verified professionals only

    [Fact]
    public async Task EligibleListNominateAndRandomPool_OnlyIncludeVerifiedExecutorProfessionals()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (verified, _) = await SeedAndLoginAsync("Verified", "verified", RoleNames.Executor);
        var (noProfile, _) = await SeedInvitedStyleExecutorAsync("No Profile", "noprofile");
        var (unverified, _) = await SeedInvitedStyleExecutorAsync("Unverified", "unverified");
        var (wrongType, _) = await SeedInvitedStyleExecutorAsync("Wrong Type", "wrongtype");
        await WithDbAsync(async db =>
        {
            db.ProfessionalProfiles.Add(new ProfessionalProfile { UserId = unverified.UserId, ProfessionType = ProfessionalType.Executor, MaxActiveCases = 5, IsAcceptingCases = true });
            db.ProfessionalProfiles.Add(new ProfessionalProfile { UserId = wrongType.UserId, ProfessionType = ProfessionalType.LegalVerifier, MaxActiveCases = 5, IsAcceptingCases = true, VerifiedAt = Time.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        });

        var eligible = await JsonAsync(await GetAsync($"/api/v1/owner/executors/eligible?vaultId={vault.VaultId}", ownerToken));
        Assert.Equal([verified.UserId], eligible.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("userId").GetInt32()));

        foreach (var candidate in new[] { noProfile, unverified, wrongType })
        {
            await AssertProblemAsync(
                await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = candidate.UserId }, ownerToken),
                422, "EXECUTOR_NOT_ELIGIBLE");
        }

        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);
        Time.Advance(TimeSpan.FromDays(121));
        await RunMonitorAsync();

        await WithDbAsync(async db =>
        {
            var assignment = await db.ExecutorAssignments.SingleAsync(a => a.VaultId == vault.VaultId);
            Assert.Equal(verified.UserId, assignment.ExecutorId);
            Assert.Equal(1, assignment.CandidatePoolSize);
        });
    }

    [Fact]
    public async Task RandomPool_WithNoVerifiedProfessional_OpensTheCaseWithoutExecutor()
    {
        var (_, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        await SeedInvitedStyleExecutorAsync("No Profile", "noprofile");
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(121));
        await RunMonitorAsync();

        await WithDbAsync(async db =>
        {
            Assert.False(await db.ExecutorAssignments.AnyAsync(a => a.VaultId == vault.VaultId));
            Assert.Null((await db.HandoverRequests.SingleAsync(r => r.VaultId == vault.VaultId)).ExecutorId);
        });
    }

    [Fact]
    public async Task RevokeExecutor_DoesNotPickAReplacement_AndTellsTheOwner()
    {
        var (owner, ownerToken, vault, _, _) = await OwnerWithVaultAsync();
        var (pro, proToken) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        await SeedAndLoginAsync("Spare", "spare", RoleNames.Executor);
        var assignmentId = (await JsonAsync(await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = pro.UserId }, ownerToken)))
            .GetProperty("assignmentId").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, proToken)).StatusCode);

        var revoke = await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken);

        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(revoke)).GetProperty("current").ValueKind);
        await WithDbAsync(async db =>
        {
            Assert.Single(await db.ExecutorAssignments.Where(a => a.VaultId == vault.VaultId).ToListAsync());
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == "VaultHasNoExecutor"));
        });
    }
}
