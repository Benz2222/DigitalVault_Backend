using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Integrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DigitalVault.Tests.TestInfrastructure;

/// <summary>Never touches the network: the test host reports email as not configured.</summary>
public sealed class NoNetworkEmailConnectivityChecker : IEmailConnectivityChecker
{
    public string? Describe() => null;

    public Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default)
        => Task.FromResult(new EmailConnectivityResult(false, "NotConfigured", "Test host: SMTP not configured."));
}

/// <summary>In-memory <see cref="IEmailSender"/>: no real mail is ever sent.</summary>
public sealed partial class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    /// <summary>When true every send throws (simulates an SMTP outage).</summary>
    public bool FailSending { get; set; }

    public IReadOnlyList<EmailMessage> Sent => _sent.ToArray();

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (FailSending)
        {
            throw new InvalidOperationException("simulated SMTP outage");
        }

        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public int CountFor(string email) => _sent.Count(m => string.Equals(m.ToAddress, email, StringComparison.OrdinalIgnoreCase));

    /// <summary>The 6-digit code of the newest mail sent to the address.</summary>
    public string LastCodeFor(string email)
    {
        var message = _sent.Last(m => string.Equals(m.ToAddress, email, StringComparison.OrdinalIgnoreCase));
        return CodePattern().Match(message.TextBody).Groups[1].Value;
    }

    [GeneratedRegex(@"\b(\d{6})\b")]
    private static partial Regex CodePattern();
}

/// <summary>
/// Test stand-in for the mail queue: delivers synchronously to the in-memory fake, so a test can read the mail right after
/// the HTTP call. Failures are swallowed exactly like the real background job does (they never fail a request).
/// </summary>
public sealed class ImmediateEmailDispatcher : IEmailDispatcher
{
    private readonly IEmailSender _sender;

    public ImmediateEmailDispatcher(IEmailSender sender)
    {
        _sender = sender;
    }

    public void Enqueue(EmailMessage message)
    {
        try
        {
            _sender.SendAsync(message).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException)
        {
            // simulated outage
        }
    }
}

/// <summary>In-memory Google ID token validator: tokens are whatever the test registers.</summary>
public sealed class FakeGoogleValidator : IGoogleTokenValidator
{
    private readonly ConcurrentDictionary<string, GoogleIdentity> _tokens = new();

    /// <summary>When set, every validation waits here, so parallel sign-ins reach the database at the same moment.</summary>
    public Barrier? Rendezvous { get; set; }

    public void Register(string token, GoogleIdentity identity) => _tokens[token] = identity;

    public Task<GoogleIdentity?> ValidateAsync(string idToken, CancellationToken ct = default)
    {
        Rendezvous?.SignalAndWait(TimeSpan.FromSeconds(10), ct);
        return Task.FromResult(_tokens.TryGetValue(idToken, out var identity) ? identity : null);
    }
}

/// <summary>
/// API host for auth tests: Production environment (independent of any Development user-secrets), a throw-away
/// database (migrated on startup), the shared <see cref="FixedTimeProvider"/> and the in-memory mail fake.
/// </summary>
public sealed class AuthApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly IDictionary<string, string?> _config;

    public AuthApiFactory(string connectionString, FixedTimeProvider time, FakeEmailSender email,
        IDictionary<string, string?>? overrides = null, string environment = "Production", bool fakeEmail = true,
        FakeGoogleValidator? google = null, bool immediateDispatch = true)
    {
        _connectionString = connectionString;
        Time = time;
        Email = email;
        Google = google ?? new FakeGoogleValidator();
        _immediateDispatch = immediateDispatch;
        Environment = environment;
        _fakeEmail = fakeEmail;
        _config = Defaults();
        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                if (pair.Value is null) _config.Remove(pair.Key); else _config[pair.Key] = pair.Value;
            }
        }
    }

    private readonly bool _fakeEmail;
    private readonly bool _immediateDispatch;

    public FakeGoogleValidator Google { get; }

    public FixedTimeProvider Time { get; }

    public FakeEmailSender Email { get; }

    public string Environment { get; }

    public static Dictionary<string, string?> Defaults() => new()
    {
        ["Database:MigrateOnStartup"] = "true",
        ["Database:SeedDevData"] = "false",
        ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
        ["Otp:HashKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
        ["Smtp:Host"] = "smtp.test.invalid",
        ["Smtp:FromAddress"] = "noreply@test.invalid",
        ["RateLimiting:Auth:PermitLimit"] = "1000",
        ["RateLimiting:Otp:PermitLimit"] = "1000",
        ["RateLimiting:Sensitive:PermitLimit"] = "1000",
        ["RateLimiting:Upload:PermitLimit"] = "1000",
        ["Encryption:Keks:1"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        ["Encryption:CurrentKekVersion"] = "1",
        ["Google:ClientId"] = "test-client-id.apps.googleusercontent.com",
        ["Cors:AllowedOrigins:0"] = "https://app.example.com",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var values = new Dictionary<string, string?>(_config) { ["ConnectionStrings:Default"] = _connectionString };
            configuration.AddInMemoryCollection(values);
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.RemoveAll<IEmailConnectivityChecker>();
            services.AddSingleton<IEmailConnectivityChecker, NoNetworkEmailConnectivityChecker>();
            services.RemoveAll<IGoogleTokenValidator>();
            services.AddSingleton<IGoogleTokenValidator>(Google);
            if (_fakeEmail)
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(Email);
                if (_immediateDispatch)
                {
                    services.RemoveAll<IEmailDispatcher>();
                    services.AddSingleton<IEmailDispatcher>(sp => new ImmediateEmailDispatcher(sp.GetRequiredService<IEmailSender>()));
                }
            }
        });
    }
}
