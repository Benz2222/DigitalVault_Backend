using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.Integration.Handover;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>Shared helpers for the Admin module integration tests (real API host + isolated PostgreSQL database).</summary>
public abstract class AdminIntegrationTestBase : HandoverIntegrationTestBase
{
    protected const string Base = "/api/v1/admin";

    protected sealed record CaseSetup(
        User Owner,
        string OwnerToken,
        User Executor,
        string ExecutorToken,
        User Beneficiary,
        Vault Vault,
        int AssignmentId,
        int CaseId);

    protected Task<(User User, string Token)> SeedAdminAsync(string name = "System Admin")
        => SeedAndLoginAsync(name, "admin", RoleNames.Admin);

    /// <summary>Owner + Executor + Beneficiary, Active vault, executor nominated and accepted, case opened (status Draft).</summary>
    protected async Task<CaseSetup> OpenDraftCaseAsync()
    {
        var (owner, ownerToken) = await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner);
        var (executor, executorToken) = await SeedAndLoginAsync("Exec One", "exec1", RoleNames.Executor);
        var (ben, _) = await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary);

        var vault = await SeedVaultAsync(owner.UserId, "Admin Case Vault", [(ben.UserId, 100.00m)]);

        var nominate = await PutJsonAsync($"/api/v1/vaults/{vault.VaultId}/executor", new { executorUserId = executor.UserId }, ownerToken);
        Assert.Equal(HttpStatusCode.OK, nominate.StatusCode);
        var assignmentId = (await JsonAsync(nominate)).GetProperty("assignmentId").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/accept", null, executorToken)).StatusCode);

        var open = await PostJsonAsync($"/api/v1/executor/assignments/{assignmentId}/handover-cases", null, executorToken);
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        var caseId = (await JsonAsync(open)).GetProperty("caseId").GetInt32();

        return new CaseSetup(owner, ownerToken, executor, executorToken, ben, vault, assignmentId, caseId);
    }

    /// <summary>Uploads a death certificate and submits the case: Draft -> Pending_Legal (needs a LegalVerifier to exist).</summary>
    protected async Task SubmitForLegalAsync(CaseSetup setup)
    {
        var cert = await PostMultipartFileAsync(
            $"/api/v1/executor/cases/{setup.CaseId}/death-certificate",
            CreateSamplePdfBytes("admin-test"),
            "cert.pdf",
            "application/pdf",
            setup.ExecutorToken);
        Assert.Equal(HttpStatusCode.Created, cert.StatusCode);

        var submit = await PostJsonAsync($"/api/v1/executor/cases/{setup.CaseId}/submit", new { note = "submit" }, setup.ExecutorToken);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
    }

    protected Task<int> PendingVerifierIdAsync(int caseId)
        => WithDbAsync(db => db.LegalVerifications
            .Where(v => v.RequestId == caseId && v.Status == LegalVerificationStatus.Pending)
            .Select(v => v.VerifierId)
            .SingleAsync());

    /// <summary>Legal approve (Pending_Legal -> Approved) by whichever verifier was assigned, then executor release (-> In_Progress).</summary>
    protected async Task ApproveAndReleaseAsync(CaseSetup setup, IEnumerable<(User User, string Token)> verifiers, bool release)
    {
        var verifierId = await PendingVerifierIdAsync(setup.CaseId);
        var token = verifiers.Single(v => v.User.UserId == verifierId).Token;

        var detail = await JsonAsync(await GetAsync($"/api/v1/legal/cases/{setup.CaseId}", token));
        var version = detail.GetProperty("version").GetString();
        var approve = await PostJsonAsync($"/api/v1/legal/cases/{setup.CaseId}/approve", new { comment = "approved", version }, token);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        if (release)
        {
            var rel = await PostJsonAsync($"/api/v1/executor/cases/{setup.CaseId}/release", new { note = "release" }, setup.ExecutorToken);
            Assert.Equal(HttpStatusCode.OK, rel.StatusCode);
        }
    }

    protected Task<HandoverRequestStatus> CaseStatusAsync(int caseId)
        => WithDbAsync(db => db.HandoverRequests.Where(r => r.RequestId == caseId).Select(r => r.Status).SingleAsync());

    protected Task<VaultStatus> VaultStatusAsync(int vaultId)
        => WithDbAsync(db => db.DigitalVaults.Where(v => v.VaultId == vaultId).Select(v => v.Status).SingleAsync());

    protected Task<List<AuditLog>> AuditsAsync(string action)
        => WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.LogId).ToListAsync());

    protected static string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    protected static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
        {
            Assert.Fail($"Expected {(int)expected} but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    protected static async Task AssertValidationAsync(HttpResponseMessage response, string? field = null)
    {
        await AssertStatusAsync(response, HttpStatusCode.BadRequest);
        if (field is not null)
        {
            var body = await JsonAsync(response);
            // Validator errors are camelCase, MVC model-binding errors for a missing property are PascalCase: accept both.
            Assert.True(body.GetProperty("errors").EnumerateObject().Any(p => p.Name.Equals(field, StringComparison.OrdinalIgnoreCase)),
                $"Expected validation error on '{field}' but body was {body}");
        }
    }

    /// <summary>Creates an Executor/LegalVerifier/Admin account through the admin API and returns its id.</summary>
    protected async Task<int> CreateUserViaAdminAsync(string adminToken, string role, string emailPrefix)
    {
        var resp = await PostJsonAsync($"{Base}/users", new
        {
            fullName = $"Provisioned {role}",
            email = NewEmail(emailPrefix),
            role,
        }, adminToken);
        await AssertStatusAsync(resp, HttpStatusCode.Created);
        return (await JsonAsync(resp)).GetProperty("userId").GetInt32();
    }
}
