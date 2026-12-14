using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// Edge cases of the executor invitation endpoints that the basic suite does not cover: role matrix, email
/// normalisation, account status, concurrency, exact expiry boundary, token secrecy and the invited-executor workflow.
/// </summary>
public sealed partial class InvitationEdgeIntegrationTests : HandoverIntegrationTestBase
{
    [GeneratedRegex(@"token=([A-Za-z0-9_\-]+)")]
    private static partial Regex TokenPattern();

    private static string InvitesUrl(int vaultId) => $"/api/v1/vaults/{vaultId}/executor-invitations";

    private string? TryTokenFromMail(string email)
    {
        var mail = Mail.Sent.LastOrDefault(m => string.Equals(m.ToAddress, email, StringComparison.OrdinalIgnoreCase) && TokenPattern().IsMatch(m.TextBody));
        return mail is null ? null : TokenPattern().Match(mail.TextBody).Groups[1].Value;
    }

    private async Task<(User Owner, string OwnerToken, Vault Vault)> OwnerWithVaultAsync(string prefix = "owner")
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Nguyen Owner", prefix, RoleNames.Owner);
        var (ben, _) = await SeedAndLoginAsync("Ben", prefix + "ben", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "Family Vault", [(ben.UserId, 100m)]);
        return (owner, ownerToken, vault);
    }

    private async Task<int> InviteAsync(int vaultId, string email, string ownerToken)
    {
        var response = await PostJsonAsync(InvitesUrl(vaultId), new { email }, ownerToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetInt32();
    }

    // ---------------------------------------------------------------- role matrix

    [Fact]
    public async Task RoleMatrix_EveryRoleAndAnonymous_OnEachInvitationEndpoint()
    {
        var (owner, ownerToken, vault) = await OwnerWithVaultAsync();
        var invitee = NewEmail("matrix");
        var id = await InviteAsync(vault.VaultId, invitee, ownerToken);
        var token = TryTokenFromMail(invitee)!;

        var others = new Dictionary<string, string>();
        foreach (var role in new[] { RoleNames.Beneficiary, RoleNames.Executor, RoleNames.LegalVerifier, RoleNames.Admin })
        {
            others[role] = (await SeedAndLoginAsync(role, "m" + role.ToLowerInvariant(), role)).Token;
        }

        // owner endpoints: only the Owner role (401 anonymous, 403 for every other role)
        Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}")).StatusCode);
        foreach (var (role, t) in others)
        {
            Assert.True(HttpStatusCode.Forbidden == (await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("x") }, t)).StatusCode, $"POST as {role}");
            Assert.True(HttpStatusCode.Forbidden == (await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", t)).StatusCode, $"DELETE as {role}");
        }

        // lookup is anonymous
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/invitations/lookup", new { token })).StatusCode);

        // recipient endpoints: 401 anonymous, any authenticated role may call (scoped by email -> 404 for the others)
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/v1/invitations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostJsonAsync($"/api/v1/invitations/{id}/decline")).StatusCode);
        foreach (var (role, t) in others)
        {
            var list = await GetAsync("/api/v1/invitations", t);
            Assert.True(HttpStatusCode.OK == list.StatusCode, $"GET as {role}");
            Assert.Empty((await JsonAsync(list)).EnumerateArray());
            await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, t), 404, "NOT_FOUND");
            await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, t), 404, "NOT_FOUND");
        }

        // the owner themselves is not the invitee either
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, ownerToken), 404, "NOT_FOUND");
        await WithDbAsync(async db => Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status));
        _ = owner;
    }

    // ---------------------------------------------------------------- IDOR

    [Fact]
    public async Task Idor_OwnerBCannotTouchOwnerAsVaultOrInvitations_AndInviteeCannotUseAnotherVaultsInvitation()
    {
        var (_, tokenA, vaultA) = await OwnerWithVaultAsync("a");
        var (_, tokenB, vaultB) = await OwnerWithVaultAsync("b");
        var (inviteeA, inviteeAToken) = await SeedAndLoginAsync("Invitee A", "ia", RoleNames.Owner);
        var (inviteeB, inviteeBToken) = await SeedAndLoginAsync("Invitee B", "ib", RoleNames.Owner);
        var idA = await InviteAsync(vaultA.VaultId, inviteeA.Email, tokenA);
        var idB = await InviteAsync(vaultB.VaultId, inviteeB.Email, tokenB);

        // B on A's vault: invite 404, revoke 404, executor view 404; A's invitation stays untouched
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vaultA.VaultId), new { email = NewEmail("q") }, tokenB), 404, "NOT_FOUND");
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(vaultA.VaultId)}/{idA}", tokenB), 404, "NOT_FOUND");
        await AssertProblemAsync(await DeleteAsync($"{InvitesUrl(vaultB.VaultId)}/{idA}", tokenB), 404, "NOT_FOUND");
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/v1/vaults/{vaultA.VaultId}/executor", tokenB)).StatusCode);

        // invitees cross over
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{idB}/accept", null, inviteeAToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{idA}/decline", null, inviteeBToken), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/999999/accept", null, inviteeAToken), 404, "NOT_FOUND");

        await WithDbAsync(async db =>
        {
            Assert.All(await db.Invitations.ToListAsync(), i => Assert.Equal(InvitationStatus.Pending, i.Status));
            Assert.Empty(await db.ExecutorAssignments.ToListAsync());
        });
    }

    // ---------------------------------------------------------------- email normalisation

    [Fact]
    public async Task EmailCaseAndWhitespace_AreNormalised_OnInviteAndOnMatching_NeverA500()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Mixed", "mixed", RoleNames.Owner);

        // padded / upper-case input: either normalised (201) or rejected (400), never 5xx
        var padded = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = $"  {invitee.Email.ToUpperInvariant()}  " }, ownerToken);
        Assert.True(padded.StatusCode is HttpStatusCode.Created or HttpStatusCode.BadRequest, $"padded invite returned {(int)padded.StatusCode}");
        if (padded.StatusCode == HttpStatusCode.BadRequest)
        {
            await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = invitee.Email.ToUpperInvariant() }, ownerToken);
        }

        var stored = await WithDbAsync(db => db.Invitations.Select(i => i.Email).ToListAsync());
        Assert.Equal(invitee.Email, Assert.Single(stored));

        var mine = await JsonAsync(await GetAsync("/api/v1/invitations", inviteeToken));
        var id = Assert.Single(mine.EnumerateArray()).GetProperty("id").GetInt32();

        // an account whose stored email is not lower-case (legacy row) still matches
        await WithDbAsync(async db =>
        {
            var u = await db.Users.SingleAsync(x => x.UserId == invitee.UserId);
            u.Email = invitee.Email.ToUpperInvariant();
            await db.SaveChangesAsync();
        });
        Assert.Single((await JsonAsync(await GetAsync("/api/v1/invitations", inviteeToken))).EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).StatusCode);
    }

    [Fact]
    public async Task InvitingTheSameAddressWithDifferentCase_StillReplacesTheOnePending()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var email = NewEmail("case").ToLowerInvariant();
        await InviteAsync(vault.VaultId, email, ownerToken);
        Time.Advance(TimeSpan.FromSeconds(61)); // the same address is subject to the 60-second cooldown
        await InviteAsync(vault.VaultId, email.ToUpperInvariant(), ownerToken);

        await WithDbAsync(async db =>
        {
            var rows = await db.Invitations.OrderBy(i => i.InvitationId).ToListAsync();
            Assert.Equal([InvitationStatus.Revoked, InvitationStatus.Pending], rows.Select(r => r.Status));
            Assert.All(rows, r => Assert.Equal(email, r.Email));
        });
    }

    // ---------------------------------------------------------------- account status

    [Theory]
    [InlineData(UserStatus.Locked)]
    [InlineData(UserStatus.Disabled)]
    public async Task LockedOrDisabledInvitee_CannotAnswer_NothingChanges(UserStatus status)
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Blocked", "blocked", RoleNames.Owner);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == invitee.UserId)).Status = status;
            await db.SaveChangesAsync();
        });

        var accept = await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken);
        Assert.NotEqual(HttpStatusCode.OK, accept.StatusCode);
        Assert.True((int)accept.StatusCode < 500, $"accept by {status} user returned {(int)accept.StatusCode}");
        var decline = await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, inviteeToken);
        Assert.True((int)decline.StatusCode < 500, $"decline by {status} user returned {(int)decline.StatusCode}");

        await WithDbAsync(async db =>
        {
            Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status);
            Assert.Empty(await db.ExecutorAssignments.ToListAsync());
            Assert.DoesNotContain(
                (await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == invitee.UserId)).Roles, r => r.RoleName == RoleNames.Executor);
        });
    }

    [Fact]
    public async Task InvitingALockedOrUnverifiedAccount_GivesTheSameAnswer_AndNoInAppNotice()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (locked, _) = await SeedAndLoginAsync("Locked", "lk", RoleNames.Owner);
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.UserId == locked.UserId)).Status = UserStatus.Locked;
            await db.SaveChangesAsync();
        });

        var response = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = locked.Email }, ownerToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(await WithDbAsync(db => db.Notifications.AnyAsync(n => n.UserId == locked.UserId && n.Type == "ExecutorInvitation")));
    }

    [Fact]
    public async Task AdminAndLegalVerifierAccept_Return422_AndDeclineStillWorks()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (admin, adminToken) = await SeedAndLoginAsync("Adm", "adm", RoleNames.Admin);
        var id = await InviteAsync(vault.VaultId, admin.Email, ownerToken);

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, adminToken), 422, "EXECUTOR_NOT_ELIGIBLE");
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/decline", null, adminToken)).StatusCode);
        await WithDbAsync(async db => Assert.Empty(await db.ExecutorAssignments.ToListAsync()));
    }

    // ---------------------------------------------------------------- concurrency

    [Fact]
    public async Task ConcurrentDoubleAccept_ExactlyOneWins_OneAssignment()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Twice", "twice", RoleNames.Owner);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)));

        Assert.All(results, r => Assert.True((int)r.StatusCode < 500, $"got {(int)r.StatusCode}"));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await WithDbAsync(async db =>
        {
            Assert.Single(await db.ExecutorAssignments.Where(a => a.VaultId == vault.VaultId).ToListAsync());
            Assert.Equal(1, await db.AuditLogs.CountAsync(l => l.Action == "Invitation.Accepted"));
        });
    }

    [Fact]
    public async Task ConcurrentAcceptAndRevoke_NeverBothSucceed_AndStateIsConsistent()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Race", "race", RoleNames.Owner);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);

        var accept = PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken);
        var revoke = DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", ownerToken);
        await Task.WhenAll(accept, revoke);

        Assert.True((int)(await accept).StatusCode < 500, $"accept {(int)(await accept).StatusCode}");
        Assert.True((int)(await revoke).StatusCode < 500, $"revoke {(int)(await revoke).StatusCode}");
        Assert.False((await accept).StatusCode == HttpStatusCode.OK && (await revoke).StatusCode == HttpStatusCode.NoContent,
            "accept and revoke must not both succeed");
        await WithDbAsync(async db =>
        {
            var status = (await db.Invitations.SingleAsync(i => i.InvitationId == id)).Status;
            var assignments = await db.ExecutorAssignments.Where(a => a.VaultId == vault.VaultId && a.Status == ExecutorAssignmentStatus.Active).CountAsync();
            Assert.Equal(status == InvitationStatus.Accepted ? 1 : 0, assignments);
            Assert.Contains(status, new[] { InvitationStatus.Accepted, InvitationStatus.Revoked });
        });
    }

    [Fact]
    public async Task TwoConcurrentInvites_NeverA500_AndAtMostOnePending()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();

        var results = await Task.WhenAll(
            PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("c1") }, ownerToken),
            PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("c2") }, ownerToken),
            PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("c3") }, ownerToken));

        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict, $"got {(int)r.StatusCode}"));
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Created);
        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.Invitations.CountAsync(i => i.VaultId == vault.VaultId && i.Status == InvitationStatus.Pending));
            Assert.Equal(results.Count(r => r.StatusCode == HttpStatusCode.Created), await db.Invitations.CountAsync(i => i.VaultId == vault.VaultId));
        });
    }

    // ---------------------------------------------------------------- state changes under a pending invitation

    [Fact]
    public async Task Accept_AfterVaultClosedBehindTheScenes_Returns409VaultInvalidState_NoAssignment()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Late", "late", RoleNames.Owner);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);
        await WithDbAsync(async db =>
        {
            (await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId)).Status = VaultStatus.Closed;
            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "VAULT_INVALID_STATE");
        await WithDbAsync(async db => Assert.Empty(await db.ExecutorAssignments.ToListAsync()));
    }

    [Fact]
    public async Task Accept_AfterVaultDeletedThroughTheApi_IsRefused_AndLookupShowsRevoked()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var email = NewEmail("gone");
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Gone", "gone", RoleNames.Owner);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);
        var token = TryTokenFromMail(invitee.Email)!;
        Assert.True((await DeleteAsync($"/api/v1/vaults/{vault.VaultId}", ownerToken)).IsSuccessStatusCode);

        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken), 409, "INVITATION_INVALID_STATE");
        var lookup = await JsonAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token }));
        Assert.Equal("Revoked", lookup.GetProperty("status").GetString());
        _ = email;
    }

    [Fact]
    public async Task Accept_AfterACaseOpenedByTheProofOfLifeTrigger_IsRefused()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Late", "late", RoleNames.Owner);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);

        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        inviteeToken = await LoginTokenAsync(invitee.Email);
        var response = await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await WithDbAsync(async db =>
        {
            Assert.DoesNotContain(
                (await db.Users.Include(u => u.Roles).SingleAsync(u => u.UserId == invitee.UserId)).Roles, r => r.RoleName == RoleNames.Executor);
            Assert.DoesNotContain(await db.ExecutorAssignments.ToListAsync(), a => a.ExecutorId == invitee.UserId);
        });
    }

    // ---------------------------------------------------------------- expiry boundary and job

    [Fact]
    public async Task ExpiryBoundary_OneSecondBeforeIsAnswerable_ExactlyAtExpiryIsExpired()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var (a, _) = await SeedAndLoginAsync("A", "ba", RoleNames.Owner);
        var createdAt = Time.GetUtcNow().UtcDateTime;
        var id = await InviteAsync(vault.VaultId, a.Email, ownerToken);
        var expiresAt = await WithDbAsync(async db => (await db.Invitations.SingleAsync(i => i.InvitationId == id)).ExpiresAt);
        Assert.Equal(createdAt.AddDays(7), expiresAt);

        Time.Set(expiresAt.AddSeconds(-1));
        var token = await LoginTokenAsync(a.Email);
        Assert.Single((await JsonAsync(await GetAsync("/api/v1/invitations", token))).EnumerateArray());
        using (var scope = Factory.Services.CreateScope())
        {
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IInvitationService>().ProcessExpiredAsync());
        }

        Time.Set(expiresAt);
        Assert.Empty((await JsonAsync(await GetAsync("/api/v1/invitations", token))).EnumerateArray());
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, token), 409, "INVITATION_EXPIRED");
        var lookupToken = TryTokenFromMail(a.Email)!;
        Assert.Equal("Expired", (await JsonAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = lookupToken }))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ExpiryJob_IsIdempotent_NoDuplicateNotices_AndLeavesAnsweredAndFreshOnesAlone()
    {
        var (owner, ownerToken, vault) = await OwnerWithVaultAsync();
        var (_, ownerToken2, vault2) = await OwnerWithVaultAsync("second");
        var (answered, answeredToken) = await SeedAndLoginAsync("Answered", "answered", RoleNames.Owner);
        var answeredId = await InviteAsync(vault2.VaultId, answered.Email, ownerToken2);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{answeredId}/decline", null, answeredToken)).StatusCode);
        var staleId = await InviteAsync(vault.VaultId, NewEmail("stale"), ownerToken);

        Time.Advance(TimeSpan.FromDays(3));
        var (_, ownerToken3, vault3) = await OwnerWithVaultAsync("third");
        var freshId = await InviteAsync(vault3.VaultId, NewEmail("fresh"), ownerToken3);
        Time.Advance(TimeSpan.FromDays(5)); // stale is 8 days old, fresh 5 days, the declined one is untouched

        for (var run = 0; run < 3; run++)
        {
            using var scope = Factory.Services.CreateScope();
            var expected = run == 0 ? 1 : 0;
            Assert.Equal(expected, await scope.ServiceProvider.GetRequiredService<IInvitationService>().ProcessExpiredAsync());
        }

        await WithDbAsync(async db =>
        {
            Assert.Equal(InvitationStatus.Expired, (await db.Invitations.SingleAsync(i => i.InvitationId == staleId)).Status);
            Assert.Equal(InvitationStatus.Declined, (await db.Invitations.SingleAsync(i => i.InvitationId == answeredId)).Status);
            Assert.Equal(1, await db.Notifications.CountAsync(n => n.UserId == owner.UserId && n.Type == "ExecutorInvitationExpired"));
            Assert.Equal(InvitationStatus.Pending, (await db.Invitations.SingleAsync(i => i.InvitationId == freshId)).Status);
            Assert.Equal(1, await db.AuditLogs.CountAsync(l => l.Action == "Invitation.Expired"));
        });
        await Task.Delay(300); // mails are dispatched in the background
        Assert.Equal(1, Mail.Sent.Count(m => m.ToAddress == owner.Email && m.Subject.Contains("expired", StringComparison.OrdinalIgnoreCase)));
    }

    // ---------------------------------------------------------------- token secrecy

    [Fact]
    public async Task Token_IsOnlyInTheInviteeMail_NotInAnyResponseAuditNotificationOrDbColumn()
    {
        var (owner, ownerToken, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Secret", "secret", RoleNames.Owner);
        var responses = new List<string>();

        var invite = await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = invitee.Email }, ownerToken);
        responses.Add(await invite.Content.ReadAsStringAsync());
        var id = JsonDocument.Parse(responses[0]).RootElement.GetProperty("id").GetInt32();
        await Task.Delay(300);
        var token = TryTokenFromMail(invitee.Email)!;
        Assert.Equal(43, token.Length);

        responses.Add(await (await PostJsonAsync("/api/v1/invitations/lookup", new { token = $" {token} " })).Content.ReadAsStringAsync());
        responses.Add(await (await GetAsync("/api/v1/invitations", inviteeToken)).Content.ReadAsStringAsync());
        responses.Add(await (await GetAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken)).Content.ReadAsStringAsync());
        responses.Add(await (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).Content.ReadAsStringAsync());
        responses.Add(await (await GetAsync($"/api/v1/vaults/{vault.VaultId}/executor", ownerToken)).Content.ReadAsStringAsync());
        responses.Add(await (await GetAsync("/api/v1/notifications", ownerToken)).Content.ReadAsStringAsync());
        Assert.DoesNotContain(responses, r => r.Contains(token));

        await Task.Delay(300);
        Assert.DoesNotContain(Mail.Sent.Where(m => m.ToAddress != invitee.Email), m => m.TextBody.Contains(token));
        await WithDbAsync(async db =>
        {
            Assert.DoesNotContain(await db.AuditLogs.Select(l => l.Action + l.EntityType + (l.Details ?? "")).ToListAsync(), x => x.Contains(token));
            Assert.DoesNotContain(await db.Notifications.Select(n => n.Title + n.Message).ToListAsync(), x => x.Contains(token));
            var row = await db.Invitations.SingleAsync(i => i.InvitationId == id);
            Assert.DoesNotContain(token, string.Join('|', row.Email, row.TokenHash, row.Status, row.InvitationType));
            Assert.Equal(64, row.TokenHash.Length);
        });
        _ = owner;
    }

    [Fact]
    public async Task Lookup_TooLongTokenIs400_WhitespaceIsTrimmed_AndAnotherToken404()
    {
        var (_, ownerToken, vault) = await OwnerWithVaultAsync();
        var email = NewEmail("look");
        await InviteAsync(vault.VaultId, email, ownerToken);
        await Task.Delay(300);
        var token = TryTokenFromMail(email)!;

        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = new string('a', 101) }), 400, "VALIDATION_FAILED");
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/invitations/lookup", new { token = $"  {token}\n" })).StatusCode);
        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = token[..^1] + (token[^1] == 'A' ? 'B' : 'A') }), 404, "NOT_FOUND");
        await AssertProblemAsync(await PostJsonAsync("/api/v1/invitations/lookup", new { token = "   " }), 400, "VALIDATION_FAILED");
    }

    // ---------------------------------------------------------------- invited executor through the whole workflow

    private async Task<(int CaseId, int AssignmentId)> AcceptedInviteeWithOpenCaseAsync(User invitee, string inviteeToken, int vaultId, string ownerToken)
    {
        var id = await InviteAsync(vaultId, invitee.Email, ownerToken);
        var accepted = await JsonAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken));
        var assignmentId = accepted.GetProperty("executorAssignmentId").GetInt32();
        var open = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, inviteeToken);
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        return ((await JsonAsync(open)).GetProperty("caseId").GetInt32(), assignmentId);
    }

    [Fact]
    public async Task InvitedExecutor_FullFlow_Open_Evidence_Submit_Approve_Release_Complete()
    {
        var (owner, ownerToken, vault) = await OwnerWithVaultAsync();
        var (verifier, verifierToken) = await SeedAndLoginAsync("Ver", "ver", RoleNames.LegalVerifier);
        var (invitee, inviteeToken) = await SeedAndLoginAsync("Invited Plain", "plainexec", RoleNames.Owner);
        var (caseId, _) = await AcceptedInviteeWithOpenCaseAsync(invitee, inviteeToken, vault.VaultId, ownerToken);

        // not allowed to submit before any evidence, even though the role is brand new
        await AssertProblemAsync(await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "n" }, inviteeToken), 422, "EVIDENCE_REQUIRED");
        Assert.Equal(HttpStatusCode.Created, (await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{caseId}/death-certificate", CreateSamplePdfBytes(), "c.pdf", "application/pdf", inviteeToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/submit", new { note = "n" }, inviteeToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/legal/cases/{caseId}/approve", new { comment = "ok" }, verifierToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{caseId}/release", new { note = "go" }, inviteeToken)).StatusCode);
        var completed = await PostJsonAsync($"/api/v1/executor/cases/{caseId}/complete", new { note = "done" }, inviteeToken);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal("Completed", (await JsonAsync(completed)).GetProperty("status").GetString());

        await WithDbAsync(async db =>
        {
            Assert.Equal(VaultStatus.Closed, (await db.DigitalVaults.SingleAsync(v => v.VaultId == vault.VaultId)).Status);
            Assert.Equal(ExecutorAssignmentStatus.Completed, (await db.ExecutorAssignments.SingleAsync(a => a.ExecutorId == invitee.UserId)).Status);
            Assert.DoesNotContain(await db.ProfessionalProfiles.ToListAsync(), p => p.UserId == invitee.UserId); // never became a "professional"
        });
        _ = owner;
        _ = verifier;
    }

    [Fact]
    public async Task InvitedExecutor_DecliningAnOpenCase_ReplacementComesOnlyFromVerifiedProfessionals()
    {
        var (owner, ownerToken, vault) = await OwnerWithVaultAsync();
        var (verified, _) = await SeedAndLoginAsync("Verified", "verified", RoleNames.Executor);
        var (noProfile, _) = await SeedInvitedStyleExecutorAsync("Other invited", "otherinv");
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Invited", "invdecl");
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, ownerToken)).StatusCode);
        var id = await InviteAsync(vault.VaultId, invitee.Email, ownerToken);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        inviteeToken = await LoginTokenAsync(invitee.Email);
        var caseId = await WithDbAsync(db => db.HandoverRequests.Where(r => r.VaultId == vault.VaultId).Select(r => r.RequestId).SingleAsync());
        var decline = await PostJsonAsync($"/api/v1/executor/cases/{caseId}/decline", new { reason = "Cannot do it" }, inviteeToken);
        Assert.Equal(HttpStatusCode.OK, decline.StatusCode);

        var newExecutor = (await JsonAsync(decline)).GetProperty("executorId");
        Assert.Equal(verified.UserId, newExecutor.GetInt32());
        await WithDbAsync(async db =>
        {
            var replacement = await db.ExecutorAssignments.SingleAsync(a => a.VaultId == vault.VaultId && a.Status == ExecutorAssignmentStatus.Pending);
            Assert.Equal(1, replacement.CandidatePoolSize);
            Assert.NotEqual(noProfile.UserId, replacement.ExecutorId);
        });
        _ = owner;
    }
}
