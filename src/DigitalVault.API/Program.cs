using DigitalVault.API.Configuration;
using DigitalVault.API.ExceptionHandling;
using DigitalVault.API.Extensions;
using DigitalVault.API.Hubs;
using DigitalVault.BLL;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Resolved lazily from the final configuration (after WebApplicationFactory/host overrides are applied).
builder.Services.AddBusinessLogic(sp => RequireConnectionString(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddAuthOptions();
builder.Services.AddApiAuthentication();
builder.Services.AddApiControllers();
builder.Services.AddApiCors();
builder.Services.AddHandoverRealtime();
builder.Services.AddApiRateLimiting();
builder.Services.AddEmailDispatch();
builder.Services.AddHandoverBackgroundJobs();
builder.Services.AddApiSwagger();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var app = builder.Build();

// Fail fast on the final configuration, before migrations / Run.
_ = RequireConnectionString(app.Configuration);

// Dev/demo convenience only (migrate / seed dev data). Guarded: runs only against a local database; otherwise skipped
// with a warning (Database:AllowRemoteStartupMigration opts migration in for a remote DB; seeding has no override).
await app.Services.RunStartupDatabaseTasksAsync(app.Configuration, app.Environment.IsDevelopment());

// Invitation emails link to the web app: outside Development an empty/localhost URL means the links will not work for recipients.
if (!app.Environment.IsDevelopment())
{
    var invitationUrl = app.Services.GetRequiredService<IOptions<DigitalVault.BLL.Configuration.FrontendOptions>>().Value.InvitationUrl?.Trim();
    if (string.IsNullOrEmpty(invitationUrl)
        || (Uri.TryCreate(invitationUrl, UriKind.Absolute, out var invitationUri) && invitationUri.IsLoopback))
    {
        app.Logger.LogWarning(
            "Frontend:InvitationUrl is empty or points to localhost; executor invitation links will not work for recipients. Set Frontend__InvitationUrl.");
    }
}

// Behind a platform proxy (e.g. Render + Cloudflare): take the client IP and scheme from the proxy. Must run first so
// the exception handler, HSTS, HTTPS redirection and the rate limiter all see the real client address and scheme.
var clientIpHeader = app.Services.GetRequiredService<IOptions<ReverseProxySettings>>().Value.ClientIpHeader;
if (!string.IsNullOrEmpty(clientIpHeader))
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedForHeaderName = clientIpHeader,
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1,
    };
    // Clearing the trusted proxy lists is acceptable only because the container is reachable solely through the
    // platform proxy, which overwrites the configured header (clients cannot supply it). Do not enable this setting
    // for a service that is directly reachable from the internet.
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
    app.UseForwardedHeaders(forwarded);
}

app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseHttpsRedirection();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseAuthentication();
// After authentication so the "sensitive" policy can be keyed by the signed-in user; before authorization so
// rejected callers are still limited.
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHub<HandoverConversationHub>("/hubs/handover-conversation").RequireCors();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

app.Run();

static string RequireConnectionString(IConfiguration configuration)
{
    var connectionString = configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Connection string 'Default' is not configured. Set it with dotnet user-secrets or the ConnectionStrings__Default environment variable.");
    }

    return connectionString;
}

public partial class Program;
