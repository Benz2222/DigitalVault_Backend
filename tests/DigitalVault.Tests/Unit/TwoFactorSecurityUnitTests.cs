using System.Security.Cryptography;
using System.Text;
using DigitalVault.API.BackgroundJobs;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit;

public sealed class TotpUnitTests
{
    // RFC 6238 Appendix B: 8-digit codes for the ASCII seeds "12345678901234567890" (SHA-1, 20 bytes),
    // "...1234567890123456789012" (SHA-256, 32 bytes) and "...1234567890123456789012345678901234567890123456789012345678901234" (SHA-512, 64 bytes).
    private static readonly byte[] Sha1Seed = Encoding.ASCII.GetBytes("12345678901234567890");
    private static readonly byte[] Sha256Seed = Encoding.ASCII.GetBytes("12345678901234567890123456789012");
    private static readonly byte[] Sha512Seed = Encoding.ASCII.GetBytes("1234567890123456789012345678901234567890123456789012345678901234");

    public static TheoryData<long, string, string, string> RfcVectors => new()
    {
        { 59L, "94287082", "46119246", "90693936" },
        { 1111111109L, "07081804", "68084774", "25091201" },
        { 1111111111L, "14050471", "67062674", "99943326" },
        { 1234567890L, "89005924", "91819424", "93441116" },
        { 2000000000L, "69279037", "90698825", "38618901" },
        { 20000000000L, "65353130", "77737706", "47863826" },
    };

    [Theory]
    [MemberData(nameof(RfcVectors))]
    public void Given_Rfc6238Vectors_When_Compute_Then_AllThreeAlgorithmsMatch(long time, string sha1, string sha256, string sha512)
    {
        Assert.Equal(sha1, Totp.Compute(Sha1Seed, time, 8, HashAlgorithmName.SHA1));
        Assert.Equal(sha256, Totp.Compute(Sha256Seed, time, 8, HashAlgorithmName.SHA256));
        Assert.Equal(sha512, Totp.Compute(Sha512Seed, time, 8, HashAlgorithmName.SHA512));
    }

    [Theory]
    [InlineData(0, "755224")]
    [InlineData(1, "287082")]
    [InlineData(2, "359152")]
    [InlineData(9, "520489")]
    public void Given_Rfc4226Vectors_When_Hotp_Then_SixDigitCodesMatch(long counter, string expected)
        => Assert.Equal(expected, Totp.Hotp(Sha1Seed, counter));

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Given_Rfc4648Vectors_When_Base32Encode_Then_NoPaddingUpperCase(string plain, string expected)
    {
        Assert.Equal(expected, Base32.Encode(Encoding.ASCII.GetBytes(plain)));
        Assert.Equal(plain, Encoding.ASCII.GetString(TestBase32.Decode(expected)));
    }

    private static readonly DateTime Now = new(2026, 12, 2, 8, 0, 10, DateTimeKind.Utc);

    private static string CodeAt(byte[] secret, int stepOffset)
        => Totp.Hotp(secret, Totp.StepAt(Now) + stepOffset);

    [Fact]
    public void Given_Secret_When_TryVerify_Then_AcceptsPreviousCurrentNextStepOnly()
    {
        var sut = new TotpService();
        var secret = sut.GenerateSecret();

        Assert.Equal(20, secret.Length);
        foreach (var offset in new[] { -1, 0, 1 })
        {
            Assert.True(sut.TryVerify(secret, CodeAt(secret, offset), Now, null, out var step));
            Assert.Equal(Totp.StepAt(Now) + offset, step);
        }

        Assert.False(sut.TryVerify(secret, CodeAt(secret, -2), Now, null, out _));
        Assert.False(sut.TryVerify(secret, CodeAt(secret, 2), Now, null, out _));
    }

    [Fact]
    public void Given_UsedStep_When_TryVerify_Then_SameOrOlderStepsAreReplays()
    {
        var sut = new TotpService();
        var secret = sut.GenerateSecret();
        Assert.True(sut.TryVerify(secret, CodeAt(secret, 0), Now, null, out var used));

        Assert.False(sut.TryVerify(secret, CodeAt(secret, 0), Now, used, out _));
        Assert.False(sut.TryVerify(secret, CodeAt(secret, -1), Now, used, out _));
        Assert.True(sut.TryVerify(secret, CodeAt(secret, 1), Now, used, out var next));
        Assert.Equal(used + 1, next);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("      ")]
    public void Given_MalformedCode_When_TryVerify_Then_False(string code)
        => Assert.False(new TotpService().TryVerify(new byte[20], code, Now, null, out _));

    [Fact]
    public void Given_Secret_When_BuildOtpauthUri_Then_StandardUriWithEscapedLabel()
    {
        var sut = new TotpService();
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");

        var uri = sut.BuildOtpauthUri("a+b@example.test", secret);

        Assert.StartsWith("otpauth://totp/DigitalVault%3Aa%2Bb%40example.test?", uri);
        Assert.Contains("secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", uri);
        Assert.Contains("issuer=DigitalVault", uri);
        Assert.Contains("digits=6", uri);
        Assert.Contains("period=30", uri);
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", sut.ToManualKey(secret));
    }
}

public sealed class EncryptionUnitTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static EncryptionService Create(Dictionary<string, string> keys, int current)
        => new(Options.Create(new EncryptionOptions { Keks = keys, CurrentKekVersion = current }));

    [Fact]
    public void Given_Plaintext_When_EncryptDecrypt_Then_RoundTripsAndEnvelopeHasDocumentedLayout()
    {
        var sut = Create(new() { ["1"] = NewKey() }, 1);
        var plain = RandomNumberGenerator.GetBytes(20);

        var envelope = sut.Encrypt(plain, 7, "totp-secret");

        Assert.Equal(2 + 12 + 16 + plain.Length, envelope.Length);
        Assert.Equal(EncryptionService.FormatVersion, envelope[0]);
        Assert.Equal(1, envelope[1]);
        Assert.False(envelope.AsSpan(30).SequenceEqual(plain), "ciphertext must differ from plaintext");
        Assert.Equal(plain, sut.Decrypt(envelope, 7, "totp-secret"));
    }

    [Fact]
    public void Given_SamePlaintext_When_EncryptTwice_Then_NonceDiffers()
    {
        var sut = Create(new() { ["1"] = NewKey() }, 1);
        var plain = new byte[20];

        var a = sut.Encrypt(plain, 1, "p");
        var b = sut.Encrypt(plain, 1, "p");

        Assert.False(a.AsSpan(2, 12).SequenceEqual(b.AsSpan(2, 12)));
        Assert.NotEqual(a, b);
    }

    [Theory]
    [InlineData(2)]   // KEK version byte
    [InlineData(5)]   // nonce
    [InlineData(20)]  // tag
    [InlineData(35)]  // ciphertext
    [InlineData(0)]   // format byte
    public void Given_TamperedEnvelope_When_Decrypt_Then_CryptographicException(int index)
    {
        var sut = Create(new() { ["1"] = NewKey(), ["2"] = NewKey() }, 1);
        var envelope = sut.Encrypt(RandomNumberGenerator.GetBytes(20), 7, "totp-secret");
        envelope[index] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => sut.Decrypt(envelope, 7, "totp-secret"));
    }

    [Fact]
    public void Given_WrongUserOrPurpose_When_Decrypt_Then_AadMismatchFails()
    {
        var sut = Create(new() { ["1"] = NewKey() }, 1);
        var envelope = sut.Encrypt(RandomNumberGenerator.GetBytes(20), 7, "totp-secret");

        Assert.ThrowsAny<CryptographicException>(() => sut.Decrypt(envelope, 8, "totp-secret"));
        Assert.ThrowsAny<CryptographicException>(() => sut.Decrypt(envelope, 7, "other-purpose"));
        Assert.NotNull(sut.Decrypt(envelope, 7, "totp-secret"));
    }

    [Fact]
    public void Given_WrongKeyOrTruncatedData_When_Decrypt_Then_Fails()
    {
        var one = Create(new() { ["1"] = NewKey() }, 1);
        var other = Create(new() { ["1"] = NewKey() }, 1);
        var envelope = one.Encrypt(RandomNumberGenerator.GetBytes(20), 7, "p");

        Assert.ThrowsAny<CryptographicException>(() => other.Decrypt(envelope, 7, "p"));
        Assert.ThrowsAny<CryptographicException>(() => one.Decrypt(envelope.AsSpan(0, 20), 7, "p"));
        Assert.ThrowsAny<CryptographicException>(() => one.Decrypt([], 7, "p"));
    }

    [Fact]
    public void Given_KeyRotation_When_NewVersionIsCurrent_Then_OldDataStillReadable_AndNewDataUsesNewVersion()
    {
        var k1 = NewKey();
        var old = Create(new() { ["1"] = k1 }, 1);
        var envelope = old.Encrypt(new byte[] { 1, 2, 3 }, 3, "p");

        var rotated = Create(new() { ["1"] = k1, ["2"] = NewKey() }, 2);

        Assert.Equal(new byte[] { 1, 2, 3 }, rotated.Decrypt(envelope, 3, "p"));
        Assert.Equal(2, rotated.Encrypt(new byte[] { 1 }, 3, "p")[1]);

        var withoutOld = Create(new() { ["2"] = NewKey() }, 2);
        Assert.ThrowsAny<CryptographicException>(() => withoutOld.Decrypt(envelope, 3, "p"));
    }

    [Theory]
    [InlineData(null, 1, false)]
    [InlineData("", 1, false)]
    [InlineData("not base64!!", 1, false)]
    [InlineData("AAAA", 1, false)]
    public void Given_BadKeys_When_Validate_Then_Fail(string? key, int current, bool ok)
    {
        var options = new EncryptionOptions { CurrentKekVersion = current };
        if (key is not null) options.Keks["1"] = key;

        Assert.Equal(ok, new EncryptionOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Given_ValidKeysAndMissingCurrentVersion_When_Validate_Then_OnlyConsistentConfigPasses()
    {
        var validator = new EncryptionOptionsValidator();
        var key = NewKey();

        Assert.True(validator.Validate(null, new EncryptionOptions { Keks = { ["1"] = key }, CurrentKekVersion = 1 }).Succeeded);
        Assert.False(validator.Validate(null, new EncryptionOptions { Keks = { ["1"] = key }, CurrentKekVersion = 2 }).Succeeded);
        Assert.False(validator.Validate(null, new EncryptionOptions { Keks = { ["0"] = key }, CurrentKekVersion = 0 }).Succeeded);
        Assert.False(validator.Validate(null, new EncryptionOptions { Keks = { ["256"] = key }, CurrentKekVersion = 256 }).Succeeded);
        Assert.False(validator.Validate(null, new EncryptionOptions()).Succeeded);

        var failure = validator.Validate(null, new EncryptionOptions { Keks = { ["1"] = "secret-value-123" }, CurrentKekVersion = 1 });
        Assert.DoesNotContain("secret-value-123", string.Join(" ", failure.Failures ?? []));
    }
}

public sealed class EmailDispatchUnitTests
{
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private sealed class FlakySender : IEmailSender
    {
        public int Calls;
        public int FailTimes;

        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref Calls) <= FailTimes)
            {
                throw new InvalidOperationException("smtp down for victim@example.test with code 123456");
            }

            return Task.CompletedTask;
        }
    }

    private static async Task RunUntilAsync(EmailDispatchJob job, Func<bool> done)
    {
        await job.StartAsync(CancellationToken.None);
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(25);
        }

        await job.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Given_TransientFailure_When_Dispatch_Then_RetriedUntilDelivered()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new FlakySender { FailTimes = 2 };
        var job = new EmailDispatchJob(queue, sender, NullLogger<EmailDispatchJob>.Instance)
        {
            RetryDelays = [TimeSpan.Zero, TimeSpan.Zero],
        };

        queue.Enqueue(new EmailMessage("victim@example.test", "s", "code 123456"));
        await RunUntilAsync(job, () => sender.Calls >= 3);

        Assert.Equal(3, sender.Calls);
    }

    [Fact]
    public async Task Given_PermanentFailure_When_Dispatch_Then_GivesUpAfterLimitAndLogsNoAddressOrCode()
    {
        var queue = new EmailDispatchQueue(NullLogger<EmailDispatchQueue>.Instance);
        var sender = new FlakySender { FailTimes = int.MaxValue };
        var logger = new CapturingLogger<EmailDispatchJob>();
        var job = new EmailDispatchJob(queue, sender, logger) { RetryDelays = [TimeSpan.Zero, TimeSpan.Zero] };

        queue.Enqueue(new EmailMessage("victim@example.test", "subject", "code 123456"));
        await RunUntilAsync(job, () => logger.Messages.Count > 0);

        Assert.Equal(3, sender.Calls);
        var logged = string.Join("\n", logger.Messages);
        Assert.DoesNotContain("victim@example.test", logged);
        Assert.DoesNotContain("123456", logged);
        Assert.DoesNotContain("subject", logged);
    }

    [Fact]
    public void Given_FullQueue_When_Enqueue_Then_DoesNotBlockOrThrow()
    {
        var logger = new CapturingLogger<EmailDispatchQueue>();
        var queue = new EmailDispatchQueue(logger);

        for (var i = 0; i < EmailDispatchQueue.Capacity + 10; i++)
        {
            queue.Enqueue(new EmailMessage("a@b.test", "s", "b"));
        }

        Assert.Equal(EmailDispatchQueue.Capacity, queue.Reader.Count);
        Assert.Equal(10, logger.Messages.Count);
        Assert.DoesNotContain("a@b.test", string.Join("\n", logger.Messages));
    }
}
