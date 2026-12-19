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

// The Docker health check runs the app with this flag: the image has no curl.
if (args.Contains("--health-probe"))
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        var r = await http.GetAsync("http://127.0.0.1:8080/health");
        return r.IsSuccessStatusCode ? 0 : 1;
    }
    catch { return 1; }
}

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
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddScoped<AppSession>();
builder.Services.AddScoped<AssistantState>();
builder.Services.AddSingleton<AssistantUsage>();
builder.Services.AddSingleton<AssistantKeys>();
// AI assistant: Cloudflare Workers AI by default. The account id and token come from server-side environment
// variables (CloudflareAI__AccountId, CloudflareAI__ApiToken) or a secret manager, never from the repository.
var cloudflareAi = config.GetSection(AccAI.Data.Ai.CloudflareAiOptions.SectionName).Get<AccAI.Data.Ai.CloudflareAiOptions>() ?? new();
builder.Services.AddSingleton(cloudflareAi);
builder.Services.AddSingleton(new AccAI.Data.Ai.AssistantRateLimiter(cloudflareAi.RequestsPerMinute));
// The provider applies its own timeout per call and lets a user's stop cancel it.
builder.Services.AddHttpClient(AssistantKeys.CloudflareHttpClient, c => c.Timeout = Timeout.InfiniteTimeSpan);
// The assistant's help about the program: built in, or a folder that is re-indexed when a file changes.
builder.Services.AddSingleton(config["Assistant:KnowledgePath"] is { Length: > 0 } helpFolder
    ? AccAI.Data.Ai.Knowledge.AccAIKnowledgeBase.FromFolder(helpFolder)
    : AccAI.Data.Ai.Knowledge.AccAIKnowledgeBase.Embedded());
// Approved legal rules from the Regulatory Intelligence Center; none until it is installed.
builder.Services.AddSingleton<AccAI.Data.Ai.IRegulatoryKnowledge>(AccAI.Data.Ai.NoRegulatoryKnowledge.Instance);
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
    // Only this site's own scripts run; Blazor talks back over a WebSocket to the same host.
    h["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
                                   "connect-src 'self' ws: wss:; font-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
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

await app.RunAsync();
return 0;

/// <summary>Lets tests start the app with WebApplicationFactory.</summary>
public partial class Program;
