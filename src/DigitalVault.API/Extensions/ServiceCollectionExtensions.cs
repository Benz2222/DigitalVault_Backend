using System.Net.Mime;
using System.Threading.RateLimiting;
using DigitalVault.API.Authentication;
using DigitalVault.API.BackgroundJobs;
using DigitalVault.API.Authorization;
using DigitalVault.API.Configuration;
using DigitalVault.API.ExceptionHandling;
using DigitalVault.API.Filters;
using DigitalVault.API.Hubs;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.Interfaces;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using DigitalVault.API.Swagger;
using Swashbuckle.AspNetCore.SwaggerGen;
using ValidationException = DigitalVault.BLL.Exceptions.ValidationException;

namespace DigitalVault.API.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Validated options for the auth module. Everything is read through the options pattern so the host's FINAL
    /// configuration (including test overrides) is used, and a bad configuration stops the host at startup.
    /// </summary>
    public static IServiceCollection AddAuthOptions(this IServiceCollection services)
    {
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName).ValidateOnStart();
        services.AddOptions<OtpOptions>().BindConfiguration(OtpOptions.SectionName).ValidateOnStart();
        services.AddOptions<SmtpOptions>().BindConfiguration(SmtpOptions.SectionName).ValidateOnStart();
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.SectionName).ValidateOnStart();
        services.AddOptions<GmailOptions>().BindConfiguration(GmailOptions.SectionName).ValidateOnStart();
        services.AddOptions<EncryptionOptions>().BindConfiguration(EncryptionOptions.SectionName).ValidateOnStart();
        services.AddOptions<GoogleOptions>().BindConfiguration(GoogleOptions.SectionName);
        services.AddOptions<VnPayOptions>().BindConfiguration(VnPayOptions.SectionName); // optional: only payment creation needs it
        services.AddOptions<CorsSettings>().BindConfiguration(CorsSettings.SectionName).ValidateOnStart();
        services.AddOptions<RateLimitSettings>().BindConfiguration(RateLimitSettings.SectionName).ValidateOnStart();
        services.AddOptions<ReverseProxySettings>().BindConfiguration(ReverseProxySettings.SectionName).ValidateOnStart();
        services.AddOptions<HandoverOptions>().BindConfiguration(HandoverOptions.SectionName).ValidateOnStart();
        services.AddOptions<ProofOfLifeOptions>().BindConfiguration(ProofOfLifeOptions.SectionName).ValidateOnStart();
        services.AddOptions<FrontendOptions>().BindConfiguration(FrontendOptions.SectionName).ValidateOnStart();

        // Env values pasted on hosting dashboards often carry a trailing newline/space. Trimming here (before validation) is safe:
        // SMTP keys and VNPay secrets never have meaningful surrounding whitespace, so trimming the password/secret is fine.
        services.PostConfigure<SmtpOptions>(o =>
        {
            o.Host = Trim(o.Host);
            o.UserName = Trim(o.UserName);
            o.Password = Trim(o.Password);
            o.FromAddress = Trim(o.FromAddress);
            o.FromName = Trim(o.FromName);
        });
        services.PostConfigure<GmailOptions>(o =>
        {
            o.ClientId = Trim(o.ClientId);
            o.ClientSecret = Trim(o.ClientSecret);
            o.RefreshToken = Trim(o.RefreshToken);
            o.FromAddress = Trim(o.FromAddress);
            o.FromName = Trim(o.FromName);
            o.TokenEndpoint = Trim(o.TokenEndpoint);
            o.SendEndpoint = Trim(o.SendEndpoint);
        });
        services.PostConfigure<VnPayOptions>(o =>
        {
            o.TmnCode = Trim(o.TmnCode);
            o.HashSecret = Trim(o.HashSecret);
            o.BaseUrl = Trim(o.BaseUrl);
            o.ReturnUrl = Trim(o.ReturnUrl);
            o.Version = Trim(o.Version);
        });

        services.AddSingleton<IValidateOptions<ReverseProxySettings>, ReverseProxySettingsValidator>();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddSingleton<IValidateOptions<OtpOptions>, OtpOptionsValidator>();
        services.AddSingleton<IValidateOptions<SmtpOptions>>(sp =>
            new SmtpOptionsValidator(required: !sp.GetRequiredService<IHostEnvironment>().IsDevelopment()
                && !EmailProviderSelector.IsGmail(sp.GetRequiredService<IOptions<EmailOptions>>().Value.Provider)));
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddSingleton<IValidateOptions<GmailOptions>, GmailOptionsValidator>();
        services.AddSingleton<IValidateOptions<EncryptionOptions>, EncryptionOptionsValidator>();
        services.AddSingleton<IValidateOptions<CorsSettings>, CorsSettingsValidator>();
        services.AddSingleton<IValidateOptions<RateLimitSettings>, RateLimitSettingsValidator>();
        services.AddSingleton<IValidateOptions<HandoverOptions>, HandoverOptionsValidator>();
        services.AddSingleton<IValidateOptions<ProofOfLifeOptions>, ProofOfLifeOptionsValidator>();
        services.AddSingleton<IValidateOptions<FrontendOptions>, FrontendOptionsValidator>();

        services.AddSingleton<DevelopmentDefaults>();
        services.AddSingleton<IPostConfigureOptions<JwtOptions>>(sp => sp.GetRequiredService<DevelopmentDefaults>());
        services.AddSingleton<IPostConfigureOptions<OtpOptions>>(sp => sp.GetRequiredService<DevelopmentDefaults>());
        services.AddSingleton<IPostConfigureOptions<EmailOptions>>(sp => sp.GetRequiredService<DevelopmentDefaults>());
        services.AddSingleton<IPostConfigureOptions<EncryptionOptions>>(sp => sp.GetRequiredService<DevelopmentDefaults>());
        return services;
    }

    private static string Trim(string? value) => value?.Trim() ?? string.Empty;

    public static IServiceCollection AddApiAuthentication(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();

        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearer>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddAuthorization(Policies.Register);
        return services;
    }

    public static IServiceCollection AddApiControllers(this IServiceCollection services)
    {
        services.AddControllers(o => o.Filters.Add<ValidationFilter>())
            .ConfigureApiBehaviorOptions(o =>
                // Malformed/missing body: same 400 shape as every other validation error.
                o.InvalidModelStateResponseFactory = context => throw new ValidationException(
                    "One or more validation errors occurred.",
                    context.ModelState
                        .Where(e => e.Value?.Errors.Count > 0)
                        .GroupBy(e => string.IsNullOrEmpty(e.Key) ? "request" : e.Key)
                        .ToDictionary(
                            g => g.Key,
                            g => g.SelectMany(e => e.Value!.Errors).Select(_ => "The value is invalid.").ToArray())));
        services.AddValidatorsFromAssemblyContaining<Program>();
        services.AddProblemDetails();
        return services;
    }

    public static IServiceCollection AddApiCors(this IServiceCollection services)
    {
        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IOptions<CorsSettings>>((cors, settings) =>
            cors.AddDefaultPolicy(policy => policy
                .WithOrigins(settings.Value.AllowedOrigins)
                .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-SignalR-User-Agent")
                .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                .AllowCredentials()));
        return services;
    }

    public static IServiceCollection AddHandoverRealtime(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<IHandoverRealtimeNotifier, SignalRHandoverNotifier>();
        return services;
    }

    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitSettings>>((limiter, settings) =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            AddIpPolicy(limiter, "auth", settings.Value.Auth);
            AddIpPolicy(limiter, "otp", settings.Value.Otp);
            AddUserPolicy(limiter, "sensitive", settings.Value.Sensitive);
            AddUserPolicy(limiter, "upload", settings.Value.Upload);
            AddUserPolicy(limiter, "inheritance", settings.Value.Inheritance);
            limiter.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                await ProblemResponses.WriteAsync(context.HttpContext, StatusCodes.Status429TooManyRequests,
                    "Too Many Requests", "RATE_LIMITED", ct);
            };
        });
        return services;
    }

    /// <summary>Per signed-in user (the sub claim); falls back to the client address for an unauthenticated caller.</summary>
    private static void AddUserPolicy(RateLimiterOptions limiter, string name, RateLimitPolicySettings settings)
        => limiter.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirst("sub")?.Value is { Length: > 0 } sub ? $"user:{sub}" : $"ip:{ClientAddress.From(context) ?? "unknown"}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = settings.PermitLimit,
                Window = TimeSpan.FromSeconds(settings.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));

    public static IServiceCollection AddEmailDispatch(this IServiceCollection services)
    {
        services.AddHostedService<EmailDispatchJob>();
        return services;
    }

    public static IServiceCollection AddHandoverBackgroundJobs(this IServiceCollection services)
    {
        services.AddHostedService<ProofOfLifeJob>();
        services.AddHostedService<HandoverTimeoutJob>();
        services.AddHostedService<SecurityAlertScanJob>();
        return services;
    }

    private static void AddIpPolicy(RateLimiterOptions limiter, string name, RateLimitPolicySettings settings)
        => limiter.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(
            // Connection address; behind the platform proxy ReverseProxy:ClientIpHeader makes it the real client IP
            // (X-Forwarded-For itself is never accepted: it is client-appendable).
            ClientAddress.From(context) ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = settings.PermitLimit,
                Window = TimeSpan.FromSeconds(settings.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));

    /// <summary>Swagger services (the UI and document endpoints are only mapped in Development or when Swagger:Enabled is true).</summary>
    public static IServiceCollection AddApiSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo { Title = "DigitalVault API", Version = "v1" });
            o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Access token from /api/v1/auth/login.",
            });
            o.SupportNonNullableReferenceTypes(); // only "string?" is documented as nullable
            // The Bearer requirement is added per operation (only for endpoints that need a signed-in user).
            o.OperationFilter<ApiDocsOperationFilter>();
            o.SchemaFilter<ApiDocsSchemaFilter>();
            o.ParameterFilter<ApiDocsParameterFilter>();
            IncludeXmlDocs(o, "DigitalVault.API.xml", "DigitalVault.BLL.xml");
        });
        return services;
    }

    /// <summary>Adds the XML summaries next to the assemblies; a missing file is simply skipped.</summary>
    private static void IncludeXmlDocs(SwaggerGenOptions options, params string[] fileNames)
    {
        foreach (var fileName in fileNames)
        {
            var path = Path.Combine(AppContext.BaseDirectory, fileName);
            if (File.Exists(path))
            {
                options.IncludeXmlComments(path);
            }
        }
    }
}
