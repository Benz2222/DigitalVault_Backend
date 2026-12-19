using System.Net;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DigitalVault.Tests.Unit;

public sealed class GmailEmailTests
{
    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        public Func<HttpRequestMessage, string, HttpResponseMessage> Respond { get; set; } = null!;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request, body));
            return Respond(request, body);
        }
    }

    private static GmailOptions Options() => new()
    {
        ClientId = "cid",
        ClientSecret = "csecret",
        RefreshToken = "rtoken",
        FromAddress = "sender@gmail.com",
        FromName = "DigitalVault",
        TokenEndpoint = "https://fake.test/token",
        SendEndpoint = "https://fake.test/send",
    };

    private static HttpResponseMessage Json(HttpStatusCode code, string json)
        => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static FakeHandler NewHandler(Func<int, HttpStatusCode>? sendStatus = null)
    {
        var tokenCount = 0;
        var sendCount = 0;
        var handler = new FakeHandler();
        handler.Respond = (req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/token")
            {
                tokenCount++;
                return Json(HttpStatusCode.OK, $"{{\"access_token\":\"tok{tokenCount}\",\"expires_in\":3600}}");
            }

            sendCount++;
            return Json(sendStatus?.Invoke(sendCount) ?? HttpStatusCode.OK, "{}");
        };
        return handler;
    }

    private static (GmailApiEmailSender Sender, GmailAccessTokenProvider Tokens, FakeTime Time) Create(FakeHandler handler, GmailOptions? options = null)
    {
        var time = new FakeTime();
        var opts = Microsoft.Extensions.Options.Options.Create(options ?? Options());
        var http = new HttpClient(handler);
        var tokens = new GmailAccessTokenProvider(http, opts, time);
        return (new GmailApiEmailSender(http, opts, tokens), tokens, time);
    }

    private static MimeMessage Decode(string json)
    {
        var raw = JsonDocument.Parse(json).RootElement.GetProperty("raw").GetString()!;
        Assert.DoesNotContain('=', raw);
        Assert.DoesNotContain('+', raw);
        Assert.DoesNotContain('/', raw);
        var b64 = raw.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        return MimeMessage.Load(new MemoryStream(Convert.FromBase64String(b64)));
    }

    [Fact]
    public async Task Given_Message_When_Send_Then_TokenRequestAndMimeAreCorrect()
    {
        var handler = NewHandler();
        var (sender, _, _) = Create(handler);

        await sender.SendAsync(new EmailMessage("to@example.com", "Xác minh email của bạn", "Mã của bạn là 123456. Cảm ơn!"));

        Assert.Equal(2, handler.Calls.Count);
        var token = handler.Calls[0];
        var form = System.Web.HttpUtility.ParseQueryString(token.Body);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal("cid", form["client_id"]);
        Assert.Equal("csecret", form["client_secret"]);
        Assert.Equal("rtoken", form["refresh_token"]);

        var send = handler.Calls[1];
        Assert.Equal("Bearer", send.Request.Headers.Authorization!.Scheme);
        Assert.Equal("tok1", send.Request.Headers.Authorization!.Parameter);
        var mime = Decode(send.Body);
        Assert.Equal("sender@gmail.com", mime.From.Mailboxes.Single().Address);
        Assert.Equal("DigitalVault", mime.From.Mailboxes.Single().Name);
        Assert.Equal("to@example.com", mime.To.Mailboxes.Single().Address);
        Assert.Equal("Xác minh email của bạn", mime.Subject);
        Assert.Equal("Mã của bạn là 123456. Cảm ơn!", mime.TextBody!.TrimEnd());
    }

    [Fact]
    public async Task Given_TwoSends_When_Send_Then_TokenCachedUntilNearExpiry_ThenRefreshed()
    {
        var handler = NewHandler();
        var (sender, _, time) = Create(handler);
        var msg = new EmailMessage("to@example.com", "s", "b");

        await sender.SendAsync(msg);
        await sender.SendAsync(msg);
        Assert.Equal(1, handler.Calls.Count(c => c.Request.RequestUri!.AbsolutePath == "/token"));

        time.Now = time.Now.AddSeconds(3600 - 30); // inside the 60 s margin
        await sender.SendAsync(msg);
        Assert.Equal(2, handler.Calls.Count(c => c.Request.RequestUri!.AbsolutePath == "/token"));
        Assert.Equal("tok2", handler.Calls[^1].Request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task Given_Unauthorized_When_Send_Then_RefreshesOnceAndRetriesOnce()
    {
        var handler = NewHandler(n => n == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        var (sender, _, _) = Create(handler);

        await sender.SendAsync(new EmailMessage("to@example.com", "s", "b"));

        var paths = handler.Calls.Select(c => c.Request.RequestUri!.AbsolutePath).ToArray();
        Assert.Equal(["/token", "/send", "/token", "/send"], paths);
        Assert.Equal("tok2", handler.Calls[3].Request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task Given_RepeatedUnauthorized_When_Send_Then_FailsWithoutLoopingAndWithoutSecrets()
    {
        var handler = NewHandler(_ => HttpStatusCode.Unauthorized);
        var (sender, _, _) = Create(handler);

        var ex = await Assert.ThrowsAsync<GmailApiException>(() => sender.SendAsync(new EmailMessage("to@example.com", "s", "b")));

        Assert.Equal(2, handler.Calls.Count(c => c.Request.RequestUri!.AbsolutePath == "/send"));
        Assert.DoesNotContain("tok", ex.Message);
        Assert.DoesNotContain("csecret", ex.Message);
    }

    [Fact]
    public async Task Given_BadRequest_When_Send_Then_PermanentFailure()
    {
        var (sender, _, _) = Create(NewHandler(_ => HttpStatusCode.BadRequest));
        await Assert.ThrowsAsync<PermanentEmailFailureException>(() => sender.SendAsync(new EmailMessage("to@example.com", "s", "b")));
    }

    [Fact]
    public async Task Given_ServerError_When_Send_Then_TransientFailure()
    {
        var (sender, _, _) = Create(NewHandler(_ => HttpStatusCode.ServiceUnavailable));
        var ex = await Assert.ThrowsAsync<GmailApiException>(() => sender.SendAsync(new EmailMessage("to@example.com", "s", "b")));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
    }

    [Fact]
    public async Task Given_MalformedAddress_When_Send_Then_PermanentFailureAndNoNetwork()
    {
        var handler = NewHandler();
        var (sender, _, _) = Create(handler);
        await Assert.ThrowsAsync<PermanentEmailFailureException>(() => sender.SendAsync(new EmailMessage("not an address", "s", "b")));
        Assert.Empty(handler.Calls);
    }

    // --- connectivity ---

    [Fact]
    public async Task Given_ValidToken_When_Check_Then_HealthyAndNoMailSent()
    {
        var handler = NewHandler();
        var (_, tokens, _) = Create(handler);
        var checker = new GmailEmailConnectivityChecker(Microsoft.Extensions.Options.Options.Create(Options()), tokens);

        var result = await checker.CheckAsync();

        Assert.True(result.Healthy);
        Assert.Equal("Healthy", result.Status);
        Assert.Equal("Gmail API (sender@gmail.com)", checker.Describe());
        Assert.DoesNotContain(handler.Calls, c => c.Request.RequestUri!.AbsolutePath == "/send");
    }

    [Fact]
    public async Task Given_TokenRejected_When_Check_Then_UnhealthyWithoutSecrets()
    {
        var handler = new FakeHandler { Respond = (_, _) => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}") };
        var (_, tokens, _) = Create(handler);
        var checker = new GmailEmailConnectivityChecker(Microsoft.Extensions.Options.Options.Create(Options()), tokens);

        var result = await checker.CheckAsync();

        Assert.False(result.Healthy);
        Assert.Equal("Unhealthy", result.Status);
        Assert.Contains("400", result.Message);
        Assert.DoesNotContain("rtoken", result.Message);
        Assert.DoesNotContain("csecret", result.Message);
    }

    [Fact]
    public async Task Given_NetworkError_When_Check_Then_UnhealthyWithExceptionType()
    {
        var handler = new FakeHandler { Respond = (_, _) => throw new HttpRequestException("boom rtoken") };
        var (_, tokens, _) = Create(handler);
        var checker = new GmailEmailConnectivityChecker(Microsoft.Extensions.Options.Options.Create(Options()), tokens);

        var result = await checker.CheckAsync();

        Assert.Equal("Unhealthy", result.Status);
        Assert.Contains("HttpRequestException", result.Message);
        Assert.DoesNotContain("rtoken", result.Message);
    }

    [Fact]
    public async Task Given_NoConfig_When_Check_Then_NotConfigured()
    {
        var handler = NewHandler();
        var options = new GmailOptions();
        var (_, tokens, _) = Create(handler, options);
        var checker = new GmailEmailConnectivityChecker(Microsoft.Extensions.Options.Options.Create(options), tokens);

        var result = await checker.CheckAsync();

        Assert.Equal("NotConfigured", result.Status);
        Assert.Null(checker.Describe());
        Assert.Empty(handler.Calls);
    }

    // --- provider selection and validation ---

    private static ServiceProvider Provider(string provider, bool smtp, bool gmail)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<EmailOptions>(o => o.Provider = provider);
        services.Configure<SmtpOptions>(o =>
        {
            if (smtp) { o.Host = "smtp.test"; o.FromAddress = "a@b.c"; }
        });
        services.Configure<GmailOptions>(o =>
        {
            if (gmail) { o.ClientId = "a"; o.ClientSecret = "b"; o.RefreshToken = "c"; o.FromAddress = "d@e.f"; }
        });
        services.AddBusinessLogic("Host=localhost;Database=x;Username=x;Password=x");
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("Gmail", false, true, typeof(GmailApiEmailSender), typeof(GmailEmailConnectivityChecker))]
    [InlineData("gmail", true, true, typeof(GmailApiEmailSender), typeof(GmailEmailConnectivityChecker))]
    [InlineData("Smtp", true, false, typeof(SmtpEmailSender), typeof(SmtpEmailConnectivityChecker))]
    [InlineData("File", true, false, typeof(FileEmailSender), typeof(NullEmailConnectivityChecker))]
    [InlineData("", true, true, typeof(SmtpEmailSender), typeof(SmtpEmailConnectivityChecker))]
    [InlineData("", false, true, typeof(FileEmailSender), typeof(SmtpEmailConnectivityChecker))]
    [InlineData("", false, false, typeof(FileEmailSender), typeof(SmtpEmailConnectivityChecker))]
    public void Given_Provider_When_Resolve_Then_ExpectedSenderAndChecker(string provider, bool smtp, bool gmail, Type sender, Type checker)
    {
        using var sp = Provider(provider, smtp, gmail);
        Assert.IsType(sender, sp.GetRequiredService<IEmailSender>());
        Assert.IsType(checker, sp.GetRequiredService<IEmailConnectivityChecker>());
    }

    [Fact]
    public void Given_GmailProviderWithoutConfig_When_Validate_Then_FailsWithoutValues()
    {
        var validator = new GmailOptionsValidator(Microsoft.Extensions.Options.Options.Create(new EmailOptions { Provider = "Gmail" }));

        var result = validator.Validate(null, new GmailOptions { ClientId = "visible-id" });

        Assert.True(result.Failed);
        Assert.Contains("Gmail:ClientSecret", result.FailureMessage);
        Assert.Contains("Gmail:RefreshToken", result.FailureMessage);
        Assert.Contains("Gmail:FromAddress", result.FailureMessage);
        Assert.DoesNotContain("visible-id", result.FailureMessage);
    }

    [Fact]
    public void Given_OtherProviderOrComplete_When_ValidateGmail_Then_Succeeds()
    {
        var smtp = new GmailOptionsValidator(Microsoft.Extensions.Options.Options.Create(new EmailOptions { Provider = "Smtp" }));
        Assert.True(smtp.Validate(null, new GmailOptions()).Succeeded);

        var gmail = new GmailOptionsValidator(Microsoft.Extensions.Options.Options.Create(new EmailOptions { Provider = "GMAIL" }));
        Assert.True(gmail.Validate(null, Options()).Succeeded);
    }

    [Fact]
    public void Given_UnknownProvider_When_Validate_Then_Fails()
    {
        Assert.True(new EmailOptionsValidator().Validate(null, new EmailOptions { Provider = "Pigeon" }).Failed);
        Assert.True(new EmailOptionsValidator().Validate(null, new EmailOptions { Provider = "gmail" }).Succeeded);
        Assert.True(new EmailOptionsValidator().Validate(null, new EmailOptions()).Succeeded);
    }

    [Fact]
    public void Given_GmailSelected_When_ValidateSmtpNotRequired_Then_SmtpMayBeEmpty()
    {
        Assert.True(new SmtpOptionsValidator(required: false).Validate(null, new SmtpOptions()).Succeeded);
        Assert.True(new SmtpOptionsValidator(required: true).Validate(null, new SmtpOptions()).Failed);
    }
}
