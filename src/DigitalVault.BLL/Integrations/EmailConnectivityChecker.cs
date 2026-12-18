using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Integrations;

/// <summary>Outcome of an email connectivity probe. <see cref="Message"/> never contains credentials.</summary>
public sealed record EmailConnectivityResult(bool Healthy, string Status, string Message);

/// <summary>Probes the configured mail transport without sending any mail.</summary>
public interface IEmailConnectivityChecker
{
    /// <summary>Provider description (host and port only, no credentials), or null when SMTP is not configured.</summary>
    string? Describe();

    Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default);
}

/// <summary>SMTP probe: connect (same TLS rules as <see cref="SmtpEmailSender"/>), authenticate, disconnect.</summary>
public sealed class SmtpEmailConnectivityChecker : IEmailConnectivityChecker
{
    private readonly SmtpOptions _options;

    public SmtpEmailConnectivityChecker(IOptions<SmtpOptions> options)
    {
        _options = options.Value;
    }

    public string? Describe() => _options.IsConfigured ? $"SMTP {_options.Host}:{_options.Port}" : null;

    public async Task<EmailConnectivityResult> CheckAsync(CancellationToken ct = default)
    {
        if (!_options.IsConfigured)
        {
            return new EmailConnectivityResult(false, "NotConfigured",
                "SMTP is not configured; mail is written to files (development fallback).");
        }

        try
        {
            using var client = new SmtpClient { Timeout = Math.Max(1, _options.TimeoutSeconds) * 1000 };
            var tls = _options.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(_options.Host, _options.Port, tls, ct);
            if (!string.IsNullOrEmpty(_options.UserName))
            {
                await client.AuthenticateAsync(_options.UserName, _options.Password, ct);
            }

            await client.DisconnectAsync(true, ct);
            return new EmailConnectivityResult(true, "Healthy",
                $"SMTP {_options.Host}:{_options.Port} connected and authenticated.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EmailConnectivityResult(false, "Unhealthy",
                $"SMTP {_options.Host}:{_options.Port} check failed ({ex.GetType().Name}).");
        }
    }
}
