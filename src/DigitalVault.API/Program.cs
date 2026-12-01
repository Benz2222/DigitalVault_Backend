using DigitalVault.API.ExceptionHandling;
using DigitalVault.BLL;

var builder = WebApplication.CreateBuilder(args);

// Resolved lazily from the final configuration (after WebApplicationFactory/host overrides are applied).
builder.Services.AddBusinessLogic(sp => RequireConnectionString(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

var app = builder.Build();

// Fail fast on the final configuration, before migrations / Run.
_ = RequireConnectionString(app.Configuration);

// Dev/demo convenience only: production config leaves this false/absent and applies migrations out-of-band.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await app.Services.MigrateDatabaseAsync();
}

app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseHttpsRedirection();

app.MapControllers();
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
