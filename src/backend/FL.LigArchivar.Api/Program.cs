using System.IO.Abstractions;
using Microsoft.AspNetCore.Authentication.Cookies;
using FL.LigArchivar.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// ── Logging format ────────────────────────────────────────────────────────────

if (string.Equals(builder.Configuration["LOG_FORMAT"], "json", StringComparison.OrdinalIgnoreCase))
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole();
}

// ── Services ─────────────────────────────────────────────────────────────────

builder.Services.AddControllers();
builder.Services.AddHealthChecks();

// Cookie-based authentication: HttpOnly, SameSite=Strict.
// Unauthenticated API requests return 401 (not a redirect to a login page).
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.Name = "LigArchivar.Auth";
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;

        // Override default redirect behaviour — return 401/403 instead of redirect.
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

// Real filesystem — singleton is safe; it carries no state.
builder.Services.AddSingleton<IFileSystem, FileSystem>();
builder.Services.AddSingleton<RenameAuditStore>();
builder.Services.AddSingleton<RawConversionStore>();
builder.Services.AddSingleton<ArchiveService>();
builder.Services.AddSingleton<AdobeDngConverter>();
builder.Services.AddSingleton<RawConversionJobs>();
builder.Services.AddHostedService(services => services.GetRequiredService<RawConversionJobs>());
builder.Services.AddSingleton<VideoDurationProbe>();
builder.Services.AddSingleton<YearOverviewService>();
builder.Services.AddSingleton<VideoOverviewJobs>();
builder.Services.AddHostedService(services => services.GetRequiredService<VideoOverviewJobs>());

// ── Pipeline ──────────────────────────────────────────────────────────────────

var app = builder.Build();

// Validate the final configuration before serving requests.
if (string.IsNullOrWhiteSpace(app.Configuration["AUTH_USERNAME"]))
    throw new InvalidOperationException("AUTH_USERNAME is required and must not be empty.");

if (string.IsNullOrWhiteSpace(app.Configuration["AUTH_PASSWORD"]))
    throw new InvalidOperationException("AUTH_PASSWORD is required and must not be empty.");

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health");

// SPA fallback: any non-file, non-API request returns index.html.
app.MapFallbackToFile("index.html");

app.Run();

// Expose Program for integration-test factory.
public partial class Program { }
