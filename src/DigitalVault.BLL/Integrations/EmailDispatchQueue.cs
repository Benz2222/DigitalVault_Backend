using System.Threading.Channels;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.Logging;

namespace DigitalVault.BLL.Integrations;

/// <summary>
/// In-process, bounded mail queue (<see cref="Channel{T}"/>). Producers (services, after commit) never block and never wait
/// for the mail server; the hosted <c>EmailDispatchJob</c> in the API reads <see cref="Reader"/> and sends. A full queue drops
/// the new message. Nothing here logs an address or a message body.
/// </summary>
public sealed class EmailDispatchQueue : IEmailDispatcher
{
    public const int Capacity = 1000;

    private readonly Channel<EmailMessage> _channel = Channel.CreateBounded<EmailMessage>(
        new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

    private readonly ILogger<EmailDispatchQueue> _logger;

    public EmailDispatchQueue(ILogger<EmailDispatchQueue> logger)
    {
        _logger = logger;
    }

    public ChannelReader<EmailMessage> Reader => _channel.Reader;

    public void Enqueue(EmailMessage message)
    {
        if (!_channel.Writer.TryWrite(message))
        {
            _logger.LogWarning("The email queue is full; a message was dropped.");
        }
    }

    /// <summary>Stops accepting messages (host shutdown); the reader drains what is left.</summary>
    public void Complete() => _channel.Writer.TryComplete();
}
