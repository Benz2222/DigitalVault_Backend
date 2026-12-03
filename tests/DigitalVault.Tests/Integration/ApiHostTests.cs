using System.Net;
using System.Text.Json;
using DigitalVault.BLL.Exceptions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DigitalVault.Tests.Integration;

public sealed class ApiHostTests
{
    // The health endpoint and exception handling never open a connection, so this database is never created.
    private const string DummyConn =
        "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";

    private sealed class ConfiguredFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder
                .UseSetting("ConnectionStrings:Default", connectionString)
                // Development appsettings enable migrate-on-startup; these tests never touch a database.
                .UseSetting("Database:MigrateOnStartup", "false")
                .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>(TestInfrastructure.AuthApiFactory.Defaults()) // required auth settings outside Development
                {
                    ["ConnectionStrings:Default"] = connectionString,
                    ["Database:MigrateOnStartup"] = "false",
                    ["Database:SeedDevData"] = "false",
                }));
    }

    private sealed class ThrowingStartupFilter : IStartupFilter
    {
        private const string Prefix = "/__test/throw/";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            // Runs after the app's own pipeline (only when no endpoint matched) but still inside UseExceptionHandler.
            app.Use(async (ctx, nxt) =>
            {
                var path = ctx.Request.Path.Value ?? string.Empty;
                if (!path.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    await nxt();
                    return;
                }

                throw path[Prefix.Length..] switch
                {
                    "validation" => new ValidationException("bad input", new Dictionary<string, string[]> { ["field"] = ["is required"] }),
                    "forbidden" => new ForbiddenException(),
                    "notfound" => new NotFoundException(),
                    "conflict" => new ConflictException(code: "CONFLICT_X"),
                    "badrequest" => new BadHttpRequestException("secret-bad-request-detail", StatusCodes.Status400BadRequest),
                    "toolarge" => new BadHttpRequestException("secret-too-large-detail", StatusCodes.Status413PayloadTooLarge),
                    "datastore" => new DataStoreException(new InvalidOperationException("SECRET-SQL-DETAIL")),
                    "rule" => new BusinessRuleException("rule broken", "RULE_X"),
                    _ => new InvalidOperationException("SECRET-INTERNAL-MESSAGE connection=Server=prod")
                };
            });
        };
    }

    private static WebApplicationFactory<Program> WithThrowEndpoints(string? environment = null) =>
        new ConfiguredFactory(DummyConn).WithWebHostBuilder(b =>
        {
            if (environment is not null) b.UseEnvironment(environment);
            b.ConfigureTestServices(s => s.AddTransient<IStartupFilter, ThrowingStartupFilter>());
        });

    [Fact]
    public async Task Given_Host_When_GetHealth_Then_200Healthy()
    {
        await using var factory = new ConfiguredFactory(DummyConn);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Given_NoConnectionString_When_HostStarts_Then_FailsFastMentioningDefault(string value)
    {
        using var factory = new ConfiguredFactory(value);

        var ex = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("'Default'", ex.Message);
    }

    private sealed class DevOverrideFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
            => builder
                .UseEnvironment("Development")
                .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = connectionString,
                    ["Database:MigrateOnStartup"] = "false",
                    ["Database:SeedDevData"] = "false",
                }));
    }

    [Fact]
    public async Task Given_DevelopmentHost_When_ConfigureAppConfigurationOverridesConnectionString_Then_DbContextUsesOverride()
    {
        await using var factory = new DevOverrideFactory(DummyConn);
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DigitalVault.DAL.Context.AppDbContext>();
        var used = new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());

        Assert.Equal("dv_never_connected", used.Database);
        Assert.Equal("localhost", used.Host);
        Assert.Equal(1, used.Port);
    }

    [Theory]
    [InlineData("validation", 400, "VALIDATION_FAILED")]
    [InlineData("forbidden", 403, "FORBIDDEN")]
    [InlineData("notfound", 404, "NOT_FOUND")]
    [InlineData("conflict", 409, "CONFLICT_X")]
    [InlineData("rule", 422, "RULE_X")]
    public async Task Given_AppException_When_Thrown_Then_MappedToProblemDetails(string kind, int status, string code)
    {
        await using var factory = WithThrowEndpoints();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/__test/throw/{kind}");

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(status, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, doc.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("traceId").GetString()));
        if (kind == "validation")
        {
            Assert.Equal("is required", doc.RootElement.GetProperty("errors").GetProperty("field")[0].GetString());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Production")]
    public async Task Given_UnknownException_When_Thrown_Then_500WithoutLeak(string? environment)
    {
        await using var factory = WithThrowEndpoints(environment);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/__test/throw/unknown");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("SECRET-INTERNAL-MESSAGE", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("   at ", body);
        Assert.DoesNotContain("stackTrace", body, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(body);
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("traceId").GetString()));
        Assert.False(doc.RootElement.TryGetProperty("code", out _));
    }

    [Theory]
    [InlineData("badrequest", 400)]
    [InlineData("toolarge", 413)]
    public async Task Given_BadHttpRequestException_When_Thrown_Then_StatusMappedWithoutDetail(string kind, int status)
    {
        await using var factory = WithThrowEndpoints();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/__test/throw/{kind}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("secret-", body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(status, doc.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Given_DataStoreException_When_Thrown_Then_500WithNoDetail()
    {
        await using var factory = WithThrowEndpoints();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/__test/throw/datastore");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("SECRET-SQL-DETAIL", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        using var doc = JsonDocument.Parse(body);
        Assert.True(!doc.RootElement.TryGetProperty("detail", out var detail) || detail.ValueKind == JsonValueKind.Null);
    }

    [Theory]
    [InlineData("conflict", 409)]
    [InlineData("unknown", 500)]
    [InlineData("toolarge", 413)]
    public async Task Given_ClientAcceptsOnlyHtml_When_Thrown_Then_FallbackStillWritesJsonProblem(string kind, int status)
    {
        await using var factory = WithThrowEndpoints();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        var response = await client.GetAsync($"/__test/throw/{kind}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        Assert.DoesNotContain("SECRET-INTERNAL-MESSAGE", body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(status, doc.RootElement.GetProperty("status").GetInt32());
    }
}
