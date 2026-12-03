using System.Net;
using System.Net.Http.Json;
using DigitalVault.DAL.Context;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace DigitalVault.Tests.Integration;

/// <summary>Startup configuration rules (fail fast outside Development) and the Development conveniences.</summary>
public sealed class AuthHostConfigTests
{
    // These hosts never reach the database.
    private const string DummyConn =
        "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";

    private static AuthApiFactory Host(string environment, Dictionary<string, string?> overrides, bool fakeEmail = true)
    {
        overrides["Database:MigrateOnStartup"] = "false";
        overrides["Database:SeedDevData"] = "false";
        return new AuthApiFactory(DummyConn, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(), overrides, environment, fakeEmail);
    }

    [Fact]
    public async Task Given_ProductionWithAllRequiredSettings_When_Start_Then_HealthOk()
    {
        await using var factory = Host("Production", []);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Theory]
    [InlineData("Jwt:SigningKey", "", "Jwt:SigningKey")]
    [InlineData("Jwt:SigningKey", "too-short-key", "Jwt:SigningKey")]
    [InlineData("Otp:HashKey", "", "Otp:HashKey")]
    [InlineData("Otp:HashKey", "0123456789012345678901234567890", "Otp:HashKey")]
    [InlineData("Jwt:Issuer", "", "Jwt:Issuer")]
    [InlineData("Smtp:Host", "", "Smtp:Host")]
    [InlineData("Smtp:FromAddress", "", "Smtp:FromAddress")]
    public void Given_ProductionWithMissingOrWeakSetting_When_Start_Then_FailsFastNamingTheSetting(string key, string value, string expected)
    {
        using var factory = Host("Production", new() { [key] = value });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expected, ex.ToString());
        // The message names the setting but never echoes a configured value.
        if (value.Length > 0)
        {
            Assert.DoesNotContain(value, ex.ToString());
        }
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://app.example.com/")]
    [InlineData("not a url")]
    public void Given_InvalidCorsOrigin_When_Start_Then_FailsFast(string origin)
    {
        using var factory = Host("Production", new() { ["Cors:AllowedOrigins:0"] = origin });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Cors:AllowedOrigins", ex.ToString());
    }

    [Fact]
    public async Task Given_DevelopmentWithoutAnyKeysOrSmtp_When_Start_Then_StartsWithRandomKeys_AndSwaggerIsAvailable()
    {
        await using var factory = Host("Development",
            new() { ["Jwt:SigningKey"] = "", ["Otp:HashKey"] = "", ["Smtp:Host"] = "", ["Smtp:FromAddress"] = "" });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var swagger = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        Assert.Contains("Bearer", await swagger.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Given_Production_When_RequestSwagger_Then_NotFound()
    {
        await using var factory = Host("Production", []);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/swagger")).StatusCode);
    }

    [Fact]
    public async Task Given_ProductionWithSwaggerEnabled_When_RequestSwagger_Then_Ok()
    {
        await using var factory = Host("Production", new() { ["Swagger:Enabled"] = "true" });
        using var client = factory.CreateClient();

        var swagger = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        Assert.Contains("Bearer", await swagger.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Given_DevelopmentConfigWithLocalOrigins_When_Preflight_Then_ViteAndCraOriginsAllowed()
    {
        // appsettings.Development.json carries the two local front-end origins; the test host must not override them.
        await using var factory = Host("Development", new() { ["Cors:AllowedOrigins:0"] = null });
        using var client = factory.CreateClient();

        foreach (var origin in new[] { "http://localhost:5173", "http://localhost:3000" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            var response = await client.SendAsync(request);
            Assert.Equal(origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        }
    }
}

/// <summary>Development host without SMTP: the verification mail lands in a file and the OTP is never logged.</summary>
public sealed class DevelopmentMailDropTests : IAsyncLifetime
{
    private readonly string _database = $"dv_devmail_{Guid.NewGuid():N}";
    private readonly string _dropDirectory = Path.Combine(Path.GetTempPath(), $"dv-mail-{Guid.NewGuid():N}");
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
        => _connectionString = await PostgresContainer.ConnectionStringForAsync(_database);

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);
        await ctx.Database.EnsureDeletedAsync();
        if (Directory.Exists(_dropDirectory))
        {
            Directory.Delete(_dropDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Given_DevelopmentWithoutSmtp_When_Register_Then_MailFileWrittenWithCode_AndUnwritableDirectoryDoesNotFailRequest()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = "",
            ["Otp:HashKey"] = "",
            ["Smtp:Host"] = "",
            ["Smtp:FromAddress"] = "",
            ["Email:DropDirectory"] = _dropDirectory,
            ["Database:SeedDevData"] = "false",
        };
        await using var factory = new AuthApiFactory(_connectionString, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(),
            overrides, "Development", fakeEmail: false);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { fullName = "Dev User", email = "dev.user@example.test", password = "Correct-Horse-Battery-9" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        // The real mail queue delivers in the background: wait for the file instead of assuming it is there already.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !(Directory.Exists(_dropDirectory) && Directory.GetFiles(_dropDirectory).Length > 0))
        {
            await Task.Delay(50);
        }

        var file = Assert.Single(Directory.GetFiles(_dropDirectory));
        var content = string.Empty;
        for (var i = 0; i < 100 && !System.Text.RegularExpressions.Regex.IsMatch(content, @"\d{6}"); i++)
        {
            try { content = await File.ReadAllTextAsync(file); } catch (IOException) { /* still being written */ }
            if (content.Length == 0) await Task.Delay(50);
        }
        Assert.Contains("To: dev.user@example.test", content);
        Assert.Matches(@"\b\d{6}\b", content);
        // The file name must not leak the address.
        Assert.DoesNotContain("dev.user", Path.GetFileName(file));

        // The code from the file verifies the account.
        var code = System.Text.RegularExpressions.Regex.Match(content, @"\b(\d{6})\b").Groups[1].Value;
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-email", new { email = "dev.user@example.test", code });
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
    }

    [Fact]
    public async Task Given_DropDirectoryThatCannotBeCreated_When_Register_Then_StillCreated()
    {
        // A path below an existing FILE can never be created, on every OS.
        var blocker = Path.Combine(Path.GetTempPath(), $"dv-blocker-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(blocker, "x");
        try
        {
            var overrides = new Dictionary<string, string?>
            {
                ["Smtp:Host"] = "",
                ["Smtp:FromAddress"] = "",
                ["Email:DropDirectory"] = Path.Combine(blocker, "mail"),
                ["Database:SeedDevData"] = "false",
            };
            await using var factory = new AuthApiFactory(_connectionString, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(),
                overrides, "Development", fakeEmail: false);
            using var client = factory.CreateClient();

            var response = await client.PostAsJsonAsync("/api/v1/auth/register",
                new { fullName = "Dev User", email = "dev.blocked@example.test", password = "Correct-Horse-Battery-9" });

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        finally
        {
            File.Delete(blocker);
        }
    }
}

/// <summary>The new migration applies on top of a database that already has InitialCreate and existing users.</summary>
public sealed class AuthMigrationUpgradeTests : IAsyncLifetime
{
    private const string InitialCreate = "20261201124810_InitialCreate";

    private readonly string _database = $"dv_upgrade_{Guid.NewGuid():N}";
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
    public async Task Given_DatabaseAtInitialCreateWithUsers_When_MigrateToLatest_Then_UsersGetDistinctStampsAndNoPendingChanges()
    {
        await using (var ctx = CreateContext())
        {
            await ctx.GetService<IMigrator>().MigrateAsync(InitialCreate);
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"USERS\" (\"FullName\", \"Email\", \"Status\", \"CreatedAt\", \"UpdatedAt\") VALUES " +
                "('A', 'a@example.test', 'Active', now(), now()), ('B', 'b@example.test', 'Active', now(), now())");
        }

        await using (var ctx = CreateContext())
        {
            await ctx.Database.MigrateAsync();
            Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
            Assert.False(ctx.Database.HasPendingModelChanges());

            var stamps = await ctx.Users.AsNoTracking().Select(u => u.SecurityStamp).ToListAsync();
            Assert.Equal(2, stamps.Count);
            Assert.DoesNotContain(Guid.Empty, stamps);
            Assert.Equal(2, stamps.Distinct().Count());
            Assert.Equal(0, await ctx.OtpChallenges.CountAsync());
        }
    }
}
