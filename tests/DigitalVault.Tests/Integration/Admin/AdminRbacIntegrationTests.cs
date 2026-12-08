using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DigitalVault.BLL.Common;

namespace DigitalVault.Tests.Integration.Admin;

/// <summary>Every admin endpoint is Admin-only: 401 without/with a bad token, 403 for every non-Admin role.</summary>
public sealed class AdminRbacIntegrationTests : AdminIntegrationTestBase
{
    private static readonly (HttpMethod Method, string Path)[] AllEndpoints =
    [
        (HttpMethod.Get, "users"),
        (HttpMethod.Get, "users/1"),
        (HttpMethod.Post, "users"),
        (HttpMethod.Delete, "users/1"),
        (HttpMethod.Put, "users/1/roles"),
        (HttpMethod.Post, "users/1/lock"),
        (HttpMethod.Post, "users/1/unlock"),
        (HttpMethod.Put, "users/1/professional-profile"),
        (HttpMethod.Get, "handover-cases"),
        (HttpMethod.Get, "handover-cases/1"),
        (HttpMethod.Post, "handover-cases/1/reassign-executor"),
        (HttpMethod.Post, "handover-cases/1/reassign-verifier"),
        (HttpMethod.Post, "handover-cases/1/cancel"),
        (HttpMethod.Get, "stats"),
        (HttpMethod.Get, "rbac-matrix"),
        (HttpMethod.Get, "settings"),
        (HttpMethod.Put, "settings/handover.coolingOffHours"),
        (HttpMethod.Get, "settings/encryption"),
        (HttpMethod.Put, "settings/encryption"),
        (HttpMethod.Get, "settings/backup"),
        (HttpMethod.Put, "settings/backup"),
        (HttpMethod.Get, "settings/dead-man-switch"),
        (HttpMethod.Put, "settings/dead-man-switch"),
        (HttpMethod.Get, "security-alerts"),
        (HttpMethod.Post, "security-alerts/1/resolve"),
        (HttpMethod.Get, "integrations"),
        (HttpMethod.Post, "integrations/ekyc/check"),
        (HttpMethod.Get, "audit-logs"),
        (HttpMethod.Get, "audit-logs/1"),
    ];

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token)
    {
        using var request = new HttpRequestMessage(method, $"{Base}/{path}");
        if (method != HttpMethod.Get)
        {
            request.Content = JsonContent.Create(new { });
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await Client.SendAsync(request);
    }

    [Fact]
    public async Task Given_NoToken_When_CallingAnyAdminEndpoint_Then_401()
    {
        var failures = new List<string>();
        foreach (var (method, path) in AllEndpoints)
        {
            var resp = await SendAsync(method, path, token: null);
            if (resp.StatusCode != HttpStatusCode.Unauthorized)
            {
                failures.Add($"{method} {path} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_GarbageToken_When_CallingAdminEndpoint_Then_401()
    {
        await AssertProblemAsync(await GetAsync($"{Base}/users", "not.a.jwt"), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_ExpiredAdminToken_When_CallingAdminEndpoint_Then_401()
    {
        var (_, adminToken) = await SeedAdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await GetAsync($"{Base}/stats", adminToken)).StatusCode);

        Time.Advance(TimeSpan.FromDays(2));

        await AssertProblemAsync(await GetAsync($"{Base}/stats", adminToken), 401, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Given_NonAdminRoles_When_CallingAnyAdminEndpoint_Then_403()
    {
        var tokens = new Dictionary<string, string>
        {
            [RoleNames.Owner] = (await SeedAndLoginAsync("Owner", "owner", RoleNames.Owner)).Token,
            [RoleNames.Executor] = (await SeedAndLoginAsync("Exec", "exec", RoleNames.Executor)).Token,
            [RoleNames.LegalVerifier] = (await SeedAndLoginAsync("Verifier", "ver", RoleNames.LegalVerifier)).Token,
            [RoleNames.Beneficiary] = (await SeedAndLoginAsync("Ben", "ben", RoleNames.Beneficiary)).Token,
        };

        var failures = new List<string>();
        foreach (var (role, token) in tokens)
        {
            foreach (var (method, path) in AllEndpoints)
            {
                var resp = await SendAsync(method, path, token);
                if (resp.StatusCode != HttpStatusCode.Forbidden)
                {
                    failures.Add($"{role}: {method} {path} -> {(int)resp.StatusCode}");
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_AdminToken_When_CallingReadEndpoints_Then_NeverForbidden()
    {
        var (_, adminToken) = await SeedAdminAsync();

        var failures = new List<string>();
        foreach (var (method, path) in AllEndpoints.Where(e => e.Method == HttpMethod.Get && !e.Path.Contains("/1", StringComparison.Ordinal)))
        {
            var resp = await SendAsync(method, path, adminToken);
            if (resp.StatusCode != HttpStatusCode.OK)
            {
                failures.Add($"{method} {path} -> {(int)resp.StatusCode}");
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public async Task Given_AdminWhoLostAdminRole_When_UsingOldToken_Then_401()
    {
        var (admin1, admin1Token) = await SeedAndLoginAsync("Admin One", "admin1", RoleNames.Admin);
        var (_, admin2Token) = await SeedAndLoginAsync("Admin Two", "admin2", RoleNames.Admin);

        var demote = await PutJsonAsync($"{Base}/users/{admin1.UserId}/roles", new { roles = new[] { RoleNames.Owner } }, admin2Token);
        await AssertStatusAsync(demote, HttpStatusCode.OK);

        await AssertProblemAsync(await GetAsync($"{Base}/users", admin1Token), 401, "UNAUTHENTICATED");
    }
}
