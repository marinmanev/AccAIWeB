using System.Security.Claims;
using System.Threading.RateLimiting;
using AccAI.Data;
using AccAI.Data.Postgres;
using AccAI.Web;
using AccAI.Web.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Infrastructure;

QuestPDF.Settings.License = LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Database: PostgreSQL on the server, a SQLite file for trying it out on a laptop.
var provider = config["Database:Provider"] ?? "Sqlite";
var connection = config.GetConnectionString("AccAI") ?? "Data Source=accai-web.db";
var options = provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
    ? PostgresDatabase.Options(connection)
    : new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite(connection).Options;
builder.Services.AddSingleton(options);

// Cookie keys survive restarts and are shared by every copy of the app that uses the same folder.
var keysDir = config["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "keys");
builder.Services.AddDataProtection().SetApplicationName("AccAI.Web").PersistKeysToFileSystem(new DirectoryInfo(keysDir));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/account/login";
        o.LogoutPath = "/account/logout";
        o.AccessDeniedPath = "/";
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Cookie.Name = "accai";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

// Slows down password guessing and sign-up spam: per IP address.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("account", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

// SAF-T files are checked against the schema in this folder; the server administrator puts NAP's newest XSD there.
AccAI.Data.Saft.NapSchemaStore.Folder = config["Saft:SchemaFolder"] ?? Path.Combine(builder.Environment.ContentRootPath, "nap");
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AppSession>();
builder.Services.AddSingleton<AssistantUsage>();
builder.Services.AddSingleton<LegalOptions>(_ => config.GetSection("Legal").Get<LegalOptions>() ?? new LegalOptions());
builder.Services.AddSingleton<SignUpOptions>(_ => config.GetSection("SignUp").Get<SignUpOptions>() ?? new SignUpOptions());
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

using (var db = new AccAIDbContext(options)) Database.Migrate(db);

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "same-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapGet("/health", () => Results.Ok("ok")).AllowAnonymous();
AccountEndpoints.Map(app);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

/// <summary>Lets tests start the app with WebApplicationFactory.</summary>
public partial class Program;
