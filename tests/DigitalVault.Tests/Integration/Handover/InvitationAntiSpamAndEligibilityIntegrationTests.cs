using System.Net;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Invitations;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>Invitation anti-spam (cooldown, daily limit), audit of implicit revocations, and re-check rules for existing holders.</summary>
public sealed class InvitationAntiSpamAndEligibilityIntegrationTests : HandoverIntegrationTestBase
{
    private static string InvitesUrl(int vaultId) => $"/api/v1/vaults/{vaultId}/executor-invitations";

    private async Task<(User Owner, string Token, Vault Vault)> OwnerWithVaultAsync(string prefix = "owner")
    {
        var (owner, token) = await SeedAndLoginAsync("Owner", prefix, RoleNames.Owner);
        var (ben, _) = await SeedAndLoginAsync("Ben", prefix + "ben", RoleNames.Beneficiary);
        var vault = await SeedVaultAsync(owner.UserId, "Vault", [(ben.UserId, 100m)]);
        return (owner, token, vault);
    }

    private async Task<int> InviteIdAsync(int vaultId, string email, string token)
    {
        var response = await PostJsonAsync(InvitesUrl(vaultId), new { email }, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetInt32();
    }

    // ---------------------------------------------------------------- M2

    [Fact]
    public async Task SameEmailWithinSixtySeconds_Returns409Cooldown_ADifferentEmailIsNot_AndItWorksAfterTheCooldown()
    {
        var (_, token, vault) = await OwnerWithVaultAsync();
        var email = NewEmail("same");
        await InviteIdAsync(vault.VaultId, email, token);

        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = email.ToUpperInvariant() }, token), 409, "INVITATION_COOLDOWN");
        await InviteIdAsync(vault.VaultId, NewEmail("typo-fixed"), token);

        Time.Advance(TimeSpan.FromSeconds(InvitationService.CooldownSeconds - 1));
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email }, token), 409, "INVITATION_COOLDOWN");
        Time.Advance(TimeSpan.FromSeconds(2));
        await InviteIdAsync(vault.VaultId, email, token);

        // the refused attempts did not create rows
        Assert.Equal(3, await WithDbAsync(db => db.Invitations.CountAsync(i => i.VaultId == vault.VaultId)));
    }

    [Fact]
    public async Task CooldownCountsEveryStatusAndEveryVaultOfTheSameOwner_ButNotOtherOwners()
    {
        var (_, token, vault) = await OwnerWithVaultAsync();
        var (_, otherToken, otherVault) = await OwnerWithVaultAsync("other");
        var email = NewEmail("shared");
        var id = await InviteIdAsync(vault.VaultId, email, token);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync($"{InvitesUrl(vault.VaultId)}/{id}", token)).StatusCode);

        // revoked is still "recent"
        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email }, token), 409, "INVITATION_COOLDOWN");
        // another owner may invite the same address
        await InviteIdAsync(otherVault.VaultId, email, otherToken);
    }

    [Fact]
    public async Task MoreThanTwentyInvitationsInTwentyFourHours_Returns422_AndTheLimitIsRolling()
    {
        var (owner, token, vault) = await OwnerWithVaultAsync();
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < InvitationService.DailyLimit; i++)
            {
                db.Invitations.Add(new Invitation
                {
                    VaultId = vault.VaultId,
                    Email = $"old{i}@x.test",
                    InvitationType = InvitationType.Executor,
                    TokenHash = $"hash{i:D4}".PadRight(64, '0'),
                    Status = InvitationStatus.Expired,
                    InvitedByUserId = owner.UserId,
                    CreatedAt = Time.GetUtcNow().UtcDateTime.AddHours(-1),
                    ExpiresAt = Time.GetUtcNow().UtcDateTime.AddHours(-1).AddDays(7),
                });
            }

            await db.SaveChangesAsync();
        });

        await AssertProblemAsync(await PostJsonAsync(InvitesUrl(vault.VaultId), new { email = NewEmail("late") }, token), 422, "INVITATION_DAILY_LIMIT");

        Time.Advance(TimeSpan.FromHours(25));
        token = await LoginTokenAsync(owner.Email);
        await InviteIdAsync(vault.VaultId, NewEmail("late"), token);
    }

    // ---------------------------------------------------------------- m2 (audit of implicit revocations)

    [Fact]
    public async Task ImplicitRevocations_AreAudited_ReplaceNominateAndVaultDelete()
    {
        var (owner, token, vault) = await OwnerWithVaultAsync();
        var first = await InviteIdAsync(vault.VaultId, NewEmail("a"), token);
        var second = await InviteIdAsync(vault.VaultId, NewEmail("b"), token); // replaces `first`

        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = pro.UserId }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/executor", token)).StatusCode);
        Time.Advance(TimeSpan.FromSeconds(2));
        var third = await InviteIdAsync(vault.VaultId, NewEmail("c"), token);
        Assert.True((await DeleteAsync($"/api/v1/vaults/{vault.VaultId}", token)).IsSuccessStatusCode);

        await WithDbAsync(async db =>
        {
            var revoked = await db.AuditLogs.Where(l => l.Action == "Invitation.Revoked").ToListAsync();
            Assert.Contains(revoked, l => l.EntityId == first && l.UserId == owner.UserId);  // replaced
            Assert.Contains(revoked, l => l.EntityId == second && l.UserId == owner.UserId); // nominate
            Assert.Contains(revoked, l => l.EntityId == third && l.UserId == owner.UserId);  // vault delete
        });
    }

    [Fact]
    public async Task ProofOfLifeCaseOpening_AuditsTheRevokedInvitation_WithNoActor()
    {
        var (_, token, vault) = await OwnerWithVaultAsync();
        await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, token)).StatusCode);
        var id = await InviteIdAsync(vault.VaultId, NewEmail("p"), token);

        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        await WithDbAsync(async db => Assert.True(await db.AuditLogs.AnyAsync(l =>
            l.Action == "Invitation.Revoked" && l.EntityId == id && l.UserId == null)));
    }

    // ---------------------------------------------------------------- M1

    [Fact]
    public async Task ExecutorNotAcceptingNewCases_StaysTheHolder_ProofOfLifeKeepsThem_AndTheyCanAcceptTheCase()
    {
        var (_, token, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Busy", "busy");
        await WithDbAsync(async db =>
        {
            db.ProfessionalProfiles.Add(new ProfessionalProfile
            {
                UserId = invitee.UserId,
                ProfessionType = ProfessionalType.Executor,
                MaxActiveCases = 1,
                IsAcceptingCases = false,
                VerifiedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        });
        var (spare, _) = await SeedAndLoginAsync("Spare", "spare", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync("/api/v1/owner/proof-of-life/confirm", null, token)).StatusCode);
        var id = await InviteIdAsync(vault.VaultId, invitee.Email, token);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(121));
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IProofOfLifeMonitorService>().ProcessDueAsync();
        }

        var request = await WithDbAsync(db => db.HandoverRequests.SingleAsync(r => r.VaultId == vault.VaultId));
        Assert.Equal(invitee.UserId, request.ExecutorId); // kept: not replaced by the other (accepting) executor
        Assert.NotEqual(spare.UserId, request.ExecutorId);
        Assert.Equal(HandoverRequestStatus.Pending_Executor, request.Status);

        inviteeToken = await LoginTokenAsync(invitee.Email);
        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/cases/{request.RequestId}/accept", null, inviteeToken)).StatusCode);
    }

    [Fact]
    public async Task ExecutorNotAcceptingNewCases_CanStillOpenACase_ButCannotBeNominated()
    {
        var (_, token, vault) = await OwnerWithVaultAsync();
        var (invitee, inviteeToken) = await SeedInvitedStyleExecutorAsync("Busy", "busy2");
        await WithDbAsync(async db =>
        {
            db.ProfessionalProfiles.Add(new ProfessionalProfile
            {
                UserId = invitee.UserId,
                ProfessionType = ProfessionalType.Executor,
                MaxActiveCases = 5,
                IsAcceptingCases = true,
                VerifiedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        });
        var id = await InviteIdAsync(vault.VaultId, invitee.Email, token);
        var assignmentId = (await JsonAsync(await PostJsonAsync($"/api/v1/invitations/{id}/accept", null, inviteeToken)))
            .GetProperty("executorAssignmentId").GetInt32();
        await WithDbAsync(async db =>
        {
            (await db.ProfessionalProfiles.SingleAsync(p => p.UserId == invitee.UserId)).IsAcceptingCases = false;
            await db.SaveChangesAsync();
        });

        // an Active holder is re-checked without "accepting new cases"/capacity
        Assert.Equal(HttpStatusCode.Created,
            (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, inviteeToken)).StatusCode);

        // while choosing a professional (nomination by id) those rules still apply
        var (other, _) = await SeedInvitedStyleExecutorAsync("Other", "other");
        await WithDbAsync(async db =>
        {
            db.ProfessionalProfiles.Add(new ProfessionalProfile
            {
                UserId = other.UserId, ProfessionType = ProfessionalType.Executor, MaxActiveCases = 5,
                IsAcceptingCases = false, VerifiedAt = Time.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
        });
        var (_, token2, vault2) = await OwnerWithVaultAsync("owner2");
        await AssertProblemAsync(
            await PutJsonAsync($"/api/v1/vaults/{vault2.VaultId}/executor", new { executorUserId = other.UserId }, token2),
            422, "EXECUTOR_NOT_ELIGIBLE");
    }

    // ---------------------------------------------------------------- m1

    [Fact]
    public async Task RevokeNotice_OffersInviteOrChoose_WhenTheVaultIsActiveWithoutAnOpenCase()
    {
        var (owner, token, vault) = await OwnerWithVaultAsync();
        var (pro, _) = await SeedAndLoginAsync("Pro", "pro", RoleNames.Executor);
        Assert.Equal(HttpStatusCode.OK, (await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = pro.UserId }, token)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await DeleteAsync($"/api/v1/vaults/{vault.VaultId}/executor", token)).StatusCode);

        var message = await WithDbAsync(db => db.Notifications
            .Where(n => n.UserId == owner.UserId && n.Type == "VaultHasNoExecutor").Select(n => n.Message).SingleAsync());
        Assert.Contains("invite a person by email", message);
        Assert.DoesNotContain("system will assign", message);
    }
}
