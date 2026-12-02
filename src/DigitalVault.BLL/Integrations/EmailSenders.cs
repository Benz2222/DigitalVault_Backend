using System.Text;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DigitalVault.BLL.Integrations;

/// <summary>SMTP delivery through MailKit. TLS is mandatory (STARTTLS, or implicit TLS on port 465).</summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly SmtpOptions _options;

    public SmtpEmailSender(IOptions<SmtpOptions> options)
    {
        _options = options.Value;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        try
        {
            mime.To.Add(MailboxAddress.Parse(message.ToAddress));
        }
        catch (Exception ex) when (ex is ParseException or FormatException or ArgumentException)
        {
            throw new PermanentEmailFailureException(ex); // retrying a malformed address never helps
        }

        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.TextBody };

        try
        {
            using var client = new SmtpClient { Timeout = Math.Max(1, _options.TimeoutSeconds) * 1000 };
            var tls = _options.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await client.ConnectAsync(_options.Host, _options.Port, tls, ct);
            if (!string.IsNullOrEmpty(_options.UserName))
            {
                await client.AuthenticateAsync(_options.UserName, _options.Password, ct);
            }

            await client.SendAsync(mime, ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (SmtpCommandException ex) when ((int)ex.StatusCode >= 500)
        {
            throw new PermanentEmailFailureException(ex); // the server refused it for good (5xx)
        }
    }
}

/// <summary>
/// Development fallback when SMTP is not configured: writes each mail to a text file (the file contains the OTP, the
/// application log never does). A failure to write is logged and swallowed so requests never fail because of it.
/// </summary>
public sealed class FileEmailSender : IEmailSender
{
    private readonly string _directory;
    private readonly ILogger<FileEmailSender> _logger;

    public FileEmailSender(IOptions<EmailOptions> options, ILogger<FileEmailSender> logger)
    {
        _directory = options.Value.DropDirectory;
        _logger = logger;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var name = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.txt";
            var content = new StringBuilder()
                .AppendLine($"To: {message.ToAddress}")
                .AppendLine($"Subject: {message.Subject}")
                .AppendLine()
                .AppendLine(message.TextBody)
                .ToString();
            await File.WriteAllTextAsync(Path.Combine(_directory, name), content, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not write the development mail file ({ExceptionType}); the mail was not delivered.",
                ex.GetType().Name);
        }
    }
}
