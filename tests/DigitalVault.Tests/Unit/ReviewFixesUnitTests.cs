using System.Collections.Concurrent;
using DigitalVault.API.BackgroundJobs;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using Google.Apis.Auth;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit;

public sealed class EmailDispatchJobFixTests
{
    private sealed class ScriptedSender : IEmailSender
    {
        private readonly Func<EmailMessage, int, Task> _behaviour;
        private readonly ConcurrentDictionary<string, int> _calls = new();
        private readonly ConcurrentQueue<string> _delivered = new();

        public ScriptedSender(Func<EmailMessage, int, Task> behaviour) => _behaviour = behaviour;

        public IReadOnlyCollection<string> Delivered => _delivered.ToArray();

        public int CallsFor(string to) => _calls.GetValueOrDefault(to);

        public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            var call = _calls.AddOrUpdate(message.ToAddress, 1, (_, n) => n + 1);
            await _behaviour(message, call);
            _delivered.Enqueue(message.ToAddress);
        }
    }

    private static EmailMessage Mail(string to) => new(to, "s", "b");

    private static async Task<bool> WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(25);
        }

        return done();
    }

    [Fact]
    public async Task Given_OperationCanceledFromTheSender_When_HostNotStopping_Then_LoopKeepsRunning()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new ScriptedSender((m, call) => m.ToAddress == "a@x.test" && call == 1
            ? throw new OperationCanceledException("smtp timeout")
            : Task.CompletedTask);
        var job = new EmailDispatchJob(queue, sender, NullLogger<EmailDispatchJob>.Instance) { RetryDelays = [TimeSpan.Zero] };
        await job.StartAsync(CancellationToken.None);

        queue.Enqueue(Mail("a@x.test"));
        queue.Enqueue(Mail("b@x.test"));

        Assert.True(await WaitAsync(() => sender.Delivered.Count == 2));
        await job.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Given_PermanentFailure_When_Dispatch_Then_NotRetried()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new ScriptedSender((_, _) => throw new PermanentEmailFailureException(new FormatException()));
        var job = new EmailDispatchJob(queue, sender, NullLogger<EmailDispatchJob>.Instance) { RetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };
        await job.StartAsync(CancellationToken.None);

        queue.Enqueue(Mail("bad@x.test"));
        await Task.Delay(300);
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(1, sender.CallsFor("bad@x.test"));
    }

    [Fact]
    public async Task Given_MailWaitingForARetry_When_AnotherMailIsQueued_Then_TheOtherIsNotBlocked()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new ScriptedSender((m, call) => m.ToAddress == "slow@x.test" && call == 1
            ? throw new InvalidOperationException("transient")
            : Task.CompletedTask);
        var job = new EmailDispatchJob(queue, sender, NullLogger<EmailDispatchJob>.Instance) { RetryDelays = [TimeSpan.FromSeconds(30)] };
        await job.StartAsync(CancellationToken.None);

        queue.Enqueue(Mail("slow@x.test"));
        queue.Enqueue(Mail("fast@x.test"));

        Assert.True(await WaitAsync(() => sender.Delivered.Contains("fast@x.test")));
        await job.StopAsync(CancellationToken.None); // does not wait the 30 s: shutdown is bounded
    }

    [Fact]
    public async Task Given_MailInFlight_When_HostStops_Then_ItIsDrainedWithinTheBound()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new ScriptedSender(async (_, _) => await Task.Delay(100));
        var job = new EmailDispatchJob(queue, sender, NullLogger<EmailDispatchJob>.Instance) { DrainTimeout = TimeSpan.FromSeconds(5) };
        await job.StartAsync(CancellationToken.None);
        for (var i = 0; i < 6; i++)
        {
            queue.Enqueue(Mail($"u{i}@x.test"));
        }

        Assert.True(await WaitAsync(() => sender.CallsFor("u0@x.test") > 0)); // the loop is running, sends are under way
        await job.StopAsync(CancellationToken.None);

        Assert.Equal(6, sender.Delivered.Count);
    }
}

public sealed class GoogleTokenValidatorFixTests
{
    // Structurally valid (3 base64url segments, JSON object header/payload); the Google call itself is faked.
    private const string WellFormedToken = "eyJhbGciOiJSUzI1NiIsImtpZCI6ImsifQ.eyJzdWIiOiIxIn0.c2ln";

    private static GoogleTokenValidator With(Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>> call)
        => new(Options.Create(new GoogleOptions { ClientId = "client.apps.googleusercontent.com" }), call);

    [Fact]
    public async Task Given_ClientSideTimeout_When_Validate_Then_503GoogleUnavailable()
    {
        var validator = With((_, _) => throw new TaskCanceledException("HttpClient timeout"));

        var error = await Assert.ThrowsAsync<ServiceUnavailableException>(() => validator.ValidateAsync(WellFormedToken));

        Assert.Equal("GOOGLE_UNAVAILABLE", error.Code);
    }

    [Fact]
    public async Task Given_CallerCancels_When_Validate_Then_CancellationIsNotReportedAsUnavailable()
    {
        using var cts = new CancellationTokenSource();
        var validator = With((_, _) => Task.Delay(Timeout.Infinite, cts.Token).ContinueWith<GoogleJsonWebSignature.Payload>(_ => throw new TaskCanceledException()));
        var pending = validator.ValidateAsync(WellFormedToken, cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}
