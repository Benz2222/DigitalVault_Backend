using System.Net;
using System.Security.Cryptography;
using DigitalVault.BLL.Interfaces;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DigitalVault.Tests.Integration;

/// <summary>Encryption key configuration: fail fast outside Development, a stable generated key inside it.</summary>
public sealed class EncryptionConfigTests
{
    private const string DummyConn = "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";

    private static AuthApiFactory Host(string environment, Dictionary<string, string?> overrides)
    {
        overrides["Database:MigrateOnStartup"] = "false";
        return new AuthApiFactory(DummyConn, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(), overrides, environment);
    }

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public async Task Given_ProductionWithKey_When_Start_Then_Healthy()
    {
        await using var factory = Host("Production", new() { ["Encryption:Keks:2"] = NewKey(), ["Encryption:CurrentKekVersion"] = "2" });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var encryption = factory.Services.GetRequiredService<IEncryptionService>();
        Assert.Equal(2, encryption.Encrypt(new byte[] { 1 }, 1, "p")[1]);
    }

    [Fact]
    public void Given_ProductionWithoutKey_When_Start_Then_FailsFastNamingTheSetting()
    {
        using var factory = Host("Production", new() { ["Encryption:Keks:1"] = null });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Encryption:Keks", ex.ToString());
    }

    [Theory]
    [InlineData("AAAA")]
    [InlineData("not base64 at all!")]
    [InlineData("")]
    public void Given_ProductionWithInvalidKey_When_Start_Then_FailsFastWithoutEchoingTheValue(string key)
    {
        using var factory = Host("Production", new() { ["Encryption:Keks:1"] = key });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Encryption:Keks", ex.ToString());
        if (key.Length > 0)
        {
            Assert.DoesNotContain(key, ex.ToString());
        }
    }

    [Fact]
    public void Given_ProductionWithCurrentVersionMissing_When_Start_Then_FailsFast()
    {
        using var factory = Host("Production", new() { ["Encryption:CurrentKekVersion"] = "7" });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Encryption:CurrentKekVersion", ex.ToString());
    }

    [Fact]
    public async Task Given_DevelopmentWithoutKey_When_StartTwice_Then_KeyFileCreatedOnceAndSecretsSurviveRestart()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dv-kek-{Guid.NewGuid():N}", "dev-kek.txt");
        try
        {
            byte[] envelope;
            await using (var first = Host("Development", new() { ["Encryption:Keks:1"] = null, ["Encryption:DevKeyFile"] = file }))
            {
                using var client = first.CreateClient();
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
                envelope = first.Services.GetRequiredService<IEncryptionService>().Encrypt(new byte[] { 9, 8, 7 }, 5, "totp-secret");
            }

            var stored = (await File.ReadAllTextAsync(file)).Trim();
            Assert.Equal(32, Convert.FromBase64String(stored).Length);

            await using (var second = Host("Development", new() { ["Encryption:Keks:1"] = null, ["Encryption:DevKeyFile"] = file }))
            {
                using var client = second.CreateClient();
                Assert.Equal(new byte[] { 9, 8, 7 }, second.Services.GetRequiredService<IEncryptionService>().Decrypt(envelope, 5, "totp-secret"));
            }

            Assert.Equal(stored, (await File.ReadAllTextAsync(file)).Trim()); // not regenerated
        }
        finally
        {
            var dir = Path.GetDirectoryName(file)!;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Given_DevelopmentKeyFileThatCannotBeWritten_When_Start_Then_FallsBackToInMemoryKey()
    {
        var blocker = Path.Combine(Path.GetTempPath(), $"dv-kek-blocker-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(blocker, "x"); // a path below a FILE can never be created
        try
        {
            await using var factory = Host("Development", new() { ["Encryption:Keks:1"] = null, ["Encryption:DevKeyFile"] = Path.Combine(blocker, "kek.txt") });
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            var encryption = factory.Services.GetRequiredService<IEncryptionService>();
            Assert.Equal(new byte[] { 1 }, encryption.Decrypt(encryption.Encrypt(new byte[] { 1 }, 1, "p"), 1, "p"));
        }
        finally
        {
            File.Delete(blocker);
        }
    }

    [Fact]
    public async Task Given_DevelopmentKeyFileWithGarbage_When_Start_Then_FileIsKeptAndInMemoryKeyUsed()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dv-kek-bad-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "not a key");
        try
        {
            await using var factory = Host("Development", new() { ["Encryption:Keks:1"] = null, ["Encryption:DevKeyFile"] = file });
            using var client = factory.CreateClient();

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal("not a key", await File.ReadAllTextAsync(file)); // never overwritten
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>With the real background queue the response never waits for the mail; failures are retried.</summary>
public sealed class RealMailQueueTests : AuthTestBase
{
    protected override bool ImmediateDispatch => false;

    private async Task<bool> WaitForAsync(Func<bool> condition, int seconds = 10)
    {
        for (var i = 0; i < seconds * 20 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    [Fact]
    public async Task Given_RealQueue_When_Register_Then_MailArrivesInTheBackground()
    {
        var email = NewEmail();

        var response = await PostAsync("/api/v1/auth/register", new { fullName = "Queue", email, password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(await WaitForAsync(() => Mail.CountFor(email) == 1), "the queued mail was not delivered");
        await VerifyAsync(email);
    }

    [Fact]
    public async Task Given_SenderDownThenUp_When_Forgot_Then_Always204AndMailDeliveredByRetry()
    {
        var email = NewEmail();
        await RegisterVerifiedAsync(email);
        Time.Advance(TimeSpan.FromMinutes(2));
        Mail.FailSending = true;

        var response = await PostAsync("/api/v1/auth/password/forgot", new { email });
        Mail.FailSending = false;

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(await WaitForAsync(() => Mail.Sent.Any(m => m.Subject.Contains("password reset code")), 8), "the retry did not deliver");
    }
}

/// <summary>The new migration on top of the Auth-part-1 schema with existing rows.</summary>
public sealed class TwoFactorMigrationUpgradeTests : IAsyncLifetime
{
    private const string Part1Migration = "20261202105051_AddAuthOtpAndSecurityStamp";

    private readonly string _database = $"dv_upgrade2_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    public async Task InitializeAsync() => _connectionString = await PostgresContainer.ConnectionStringForAsync(_database);

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Given_Part1SchemaWithRows_When_MigrateToLatest_Then_RowsSurviveAndNewConstraintsApply()
    {
        await using (var ctx = CreateContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(Part1Migration);
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"USERS\" (\"FullName\", \"Email\", \"Status\", \"SecurityStamp\", \"CreatedAt\", \"UpdatedAt\") " +
                "VALUES ('Old User', 'old@example.test', 'Active', gen_random_uuid(), now(), now())");
            var userId = await ctx.Database.SqlQueryRaw<int>("SELECT \"UserId\" AS \"Value\" FROM \"USERS\" WHERE \"Email\" = 'old@example.test'").SingleAsync();
            await ctx.Database.ExecuteSqlAsync(
                $"INSERT INTO \"AUTHENTICATIONS\" (\"UserId\", \"PasswordHash\", \"FailedLoginCount\", \"CreatedAt\", \"UpdatedAt\", \"ConcurrencyStamp\") VALUES ({userId}, 'hash', 2, now(), now(), gen_random_uuid())");
            var live = new string('1', 64);
            var rotated = new string('2', 64);
            await ctx.Database.ExecuteSqlAsync(
                $"INSERT INTO \"REFRESH_TOKENS\" (\"UserId\", \"TokenHash\", \"FamilyId\", \"ExpiresAt\", \"CreatedAt\", \"RevokedAt\", \"RevokedReason\", \"ConcurrencyStamp\") VALUES ({userId}, {live}, gen_random_uuid(), now() + interval '1 day', now(), NULL, NULL, gen_random_uuid()), ({userId}, {rotated}, gen_random_uuid(), now() + interval '1 day', now(), now(), 'Rotated', gen_random_uuid())");
            var codeHash = new string('c', 64);
            await ctx.Database.ExecuteSqlAsync(
                $"INSERT INTO \"OTP_CHALLENGES\" (\"UserId\", \"Purpose\", \"CodeHash\", \"ExpiresAt\", \"AttemptCount\", \"CreatedAt\", \"ConcurrencyStamp\") VALUES ({userId}, 'PasswordReset', {codeHash}, now() + interval '5 minutes', 1, now(), gen_random_uuid())");
            await ctx.Database.ExecuteSqlAsync(
                $"INSERT INTO \"TWO_FACTOR_AUTHS\" (\"UserId\", \"Method\", \"IsEnabled\", \"CreatedAt\", \"UpdatedAt\", \"ConcurrencyStamp\") VALUES ({userId}, 'Email', true, now(), now(), gen_random_uuid())");
        }

        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
            Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
            Assert.False(ctx.Database.HasPendingModelChanges());

            var user = await ctx.Users.Include(u => u.Authentication).SingleAsync();
            Assert.Equal("Old User", user.FullName);
            Assert.Equal(2, user.Authentication!.FailedLoginCount);
            var tokens = await ctx.RefreshTokens.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            Assert.Equal(2, tokens.Count);
            Assert.All(tokens, t => { Assert.Null(t.CreatedByIp); Assert.Null(t.UserAgent); });
            Assert.Equal(RefreshTokenRevokedReason.Rotated, tokens[1].RevokedReason);
            Assert.Equal(1, await ctx.OtpChallenges.CountAsync(c => c.Purpose == OtpPurpose.PasswordReset && c.AttemptCount == 1));
            Assert.True(await ctx.TwoFactorAuths.AnyAsync(t => t.IsEnabled && t.Method == TwoFactorMethod.Email));
            var factor = await ctx.TwoFactorAuths.SingleAsync();
            Assert.Equal(0, factor.FailedCount); // the new NOT NULL column is filled for rows that already existed
            Assert.Null(factor.LockedUntil);
            Assert.All(tokens, t => Assert.Null(t.SecurityStamp)); // old sessions have no stamp: refresh refuses them
            Assert.Equal(0, await ctx.LoginChallenges.CountAsync());
            Assert.Equal(0, await ctx.TwoFactorRecoveryCodes.CountAsync());
            Assert.Equal(0, await ctx.ExternalLogins.CountAsync());

            // New CHECK values are accepted ...
            ctx.OtpChallenges.Add(new OtpChallenge { UserId = user.UserId, Purpose = OtpPurpose.TwoFactorSetup, CodeHash = new string('d', 64), ExpiresAt = DateTime.UtcNow.AddMinutes(5) });
            var first = await ctx.RefreshTokens.SingleAsync(t => t.Id == tokens[0].Id);
            first.RevokedAt = DateTime.UtcNow;
            first.RevokedReason = RefreshTokenRevokedReason.SessionRevoked;
            await ctx.SaveChangesAsync();
        }

        // ... bogus ones are not, and the new unique indexes hold.
        await using (var ctx = CreateContext())
        {
            var bogus = await Assert.ThrowsAsync<PostgresException>(() => ctx.Database.ExecuteSqlRawAsync(
                "UPDATE \"OTP_CHALLENGES\" SET \"Purpose\" = 'Bogus'"));
            Assert.Equal("23514", bogus.SqlState);

            var user = await ctx.Users.SingleAsync();
            ctx.ExternalLogins.Add(new ExternalLogin { UserId = user.UserId, Provider = "Google", ProviderSubject = "s1" });
            await ctx.SaveChangesAsync();

            ctx.ExternalLogins.Add(new ExternalLogin { UserId = user.UserId, Provider = "Google", ProviderSubject = "s2" });
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync()); // one Google link per user
        }

        await using (var ctx = CreateContext())
        {
            var other = new User { FullName = "Other", Email = "other@example.test", Status = UserStatus.Active };
            ctx.Users.Add(other);
            await ctx.SaveChangesAsync();
            ctx.ExternalLogins.Add(new ExternalLogin { UserId = other.UserId, Provider = "Google", ProviderSubject = "s1" });
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync()); // one user per Google subject
        }
    }
}
