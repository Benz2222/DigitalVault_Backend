using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>One migrated throw-away database + API host per test; helpers for the auth HTTP flow.</summary>
public abstract class AuthTestBase : IAsyncLifetime
{
    /// <summary>Compliant with the new-password policy (12+ characters, letters and digits).</summary>
    protected const string Password = "Correct-Horse-Battery-9";

    private readonly string _database = $"dv_auth_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    protected FixedTimeProvider Time { get; } = new(DateTime.UtcNow);

    protected FakeEmailSender Mail { get; } = new();

    protected FakeGoogleValidator Google { get; } = new();

    protected AuthApiFactory Factory { get; private set; } = null!;

    protected HttpClient Client { get; private set; } = null!;

    /// <summary>False = use the real background mail queue instead of the synchronous test dispatcher.</summary>
    protected virtual bool ImmediateDispatch => true;

    /// <summary>Per-test configuration overrides (applied after the defaults).</summary>
    protected virtual IDictionary<string, string?>? ConfigOverrides => null;

    public async Task InitializeAsync()
    {
        _connectionString = await PostgresContainer.ConnectionStringForAsync(_database);
        Factory = new AuthApiFactory(_connectionString, Time, Mail, ConfigOverrides, google: Google, immediateDispatch: ImmediateDispatch);
        Client = Factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);
        await ctx.Database.EnsureDeletedAsync();
    }

    protected static string NewEmail() => $"User.{Guid.NewGuid():N}@Example.test";

    protected async Task<HttpResponseMessage> PostAsync(string path, object body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected Task<HttpResponseMessage> PutAsync(string path, object body, string? bearer) => SendAsync(HttpMethod.Put, path, body, bearer);

    protected Task<HttpResponseMessage> DeleteAsync(string path, string? bearer) => SendAsync(HttpMethod.Delete, path, null, bearer);

    protected static string Access(JsonElement tokens) => tokens.GetProperty("accessToken").GetString()!;

    protected static string Refresh(JsonElement tokens) => tokens.GetProperty("refreshToken").GetString()!;

    /// <summary>The 6-digit code an authenticator app would show for the secret at the (fake) current time.</summary>
    protected string TotpNow(byte[] secret, int stepOffset = 0)
        => Totp.Compute(secret, new DateTimeOffset(Time.GetUtcNow().UtcDateTime.AddSeconds(30 * stepOffset)).ToUnixTimeSeconds());

    protected sealed record TotpEnrollment(byte[] Secret, IReadOnlyList<string> RecoveryCodes, JsonElement Tokens);

    /// <summary>Signs in (password), sets up and enables TOTP, then moves the clock one step on so codes are fresh.</summary>
    protected async Task<TotpEnrollment> EnrollTotpAsync(string email, string password = Password)
    {
        var tokens = await LoginOkAsync(email, password);
        var setup = await PostAsync("/api/v1/me/2fa/totp/setup", new { password }, Access(tokens));
        Assert.Equal(System.Net.HttpStatusCode.OK, setup.StatusCode);
        var secret = TestBase32.Decode((await JsonAsync(setup)).GetProperty("manualKey").GetString()!);

        var enable = await PostAsync("/api/v1/me/2fa/totp/enable", new { code = TotpNow(secret) }, Access(tokens));
        Assert.Equal(System.Net.HttpStatusCode.OK, enable.StatusCode);
        var body = await JsonAsync(enable);
        var codes = body.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Time.Advance(TimeSpan.FromSeconds(30));
        return new TotpEnrollment(secret, codes, body.GetProperty("tokens"));
    }

    protected async Task<JsonElement> LoginChallengeAsync(string email, string password = Password)
    {
        var response = await LoginAsync(email, password);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        return await JsonAsync(response);
    }

    protected Task<HttpResponseMessage> VerifyTwoFactorAsync(JsonElement challenge, string code)
        => PostAsync("/api/v1/auth/2fa/verify", new { challengeId = challenge.GetProperty("challengeId").GetString(), code });

    protected async Task<HttpResponseMessage> GetAsync(string path, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    protected async Task<JsonElement> RegisterAsync(string email, string password = Password)
    {
        var response = await PostAsync("/api/v1/auth/register", new { fullName = "Test Owner", email, password });
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    protected async Task VerifyAsync(string email)
    {
        var response = await PostAsync("/api/v1/auth/verify-email", new { email, code = Mail.LastCodeFor(email) });
        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
    }

    protected async Task<JsonElement> RegisterVerifiedAsync(string email, string password = Password)
    {
        var registered = await RegisterAsync(email, password);
        await VerifyAsync(email);
        return registered;
    }

    protected async Task<HttpResponseMessage> LoginAsync(string email, string password = Password)
        => await PostAsync("/api/v1/auth/login", new { email, password });

    protected async Task<JsonElement> LoginOkAsync(string email, string password = Password)
    {
        var response = await LoginAsync(email, password);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    protected async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected async Task WithDbAsync(Func<AppDbContext, Task> action)
        => await WithDbAsync(async db =>
        {
            await action(db);
            return 0;
        });

    protected static async Task AssertProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await JsonAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal(status, body.GetProperty("status").GetInt32());
    }
}
