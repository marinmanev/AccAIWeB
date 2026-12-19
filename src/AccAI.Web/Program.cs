using System.Security.Claims;
using System.Threading.RateLimiting;
using AccAI.Data;
using AccAI.Data.Postgres;
using AccAI.Web;
using AccAI.Web.Components;
using AccAI.Web.Regulatory;
using AccAI.Data.Regulatory;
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
// Approved legal rules in force from the Regulatory Intelligence Center (shared law, read without an office).
builder.Services.AddSingleton<AccAI.Data.Ai.IRegulatoryKnowledge>(_ =>
    new AccAI.Data.Ai.RegulatoryRuleKnowledge(() => new AccAIDbContext(options, new RegulatoryActor("system:assistant"))));
builder.Services.AddSingleton<LegalOptions>(_ => config.GetSection("Legal").Get<LegalOptions>() ?? new LegalOptions());
builder.Services.AddSingleton<SignUpOptions>(_ => config.GetSection("SignUp").Get<SignUpOptions>() ?? new SignUpOptions());
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// Regulatory Intelligence Center: monitors the official sources, analyses new acts and prepares rule versions.
// Nothing becomes active without approval by a person listed in Regulatory:Administrators.
var monitorOptions = config.GetSection("Regulatory:Monitor").Get<RegulatoryMonitorOptions>() ?? new RegulatoryMonitorOptions();
var sourceOptions = config.GetSection("Regulatory:Sources").Get<RegulatorySourceOptions>() ?? new RegulatorySourceOptions();
var smtpOptions = config.GetSection("Regulatory:Smtp").Get<SmtpOptions>() ?? new SmtpOptions();
var gitHubOptions = config.GetSection("Regulatory:GitHub").Get<GitHubProposalOptions>() ?? new GitHubProposalOptions();
var archiveRoot = Path.IsPathRooted(monitorOptions.StoragePath) ? monitorOptions.StoragePath : Path.Combine(builder.Environment.ContentRootPath, monitorOptions.StoragePath);
builder.Services.AddSingleton(monitorOptions);
builder.Services.AddSingleton(sourceOptions);
builder.Services.AddSingleton(new RegulatoryDocumentStore(archiveRoot));
builder.Services.AddSingleton<RegulatoryAccess>();
builder.Services.AddSingleton<RegulatoryMonitorTrigger>();
builder.Services.AddSingleton(_ => new RetryPolicy(4, TimeSpan.FromSeconds(5)));
builder.Services.AddSingleton<IGazetteSource>(sp => new StateGazetteClient(
    // dv.parliament.bg is a JSF site: further result pages and the issue PDF need the session cookie of the page they come from.
    new HttpClient(new HttpClientHandler { CookieContainer = new System.Net.CookieContainer(), UseCookies = true, AutomaticDecompression = System.Net.DecompressionMethods.All })
    { Timeout = TimeSpan.FromSeconds(sourceOptions.TimeoutSeconds) }, sourceOptions, sp.GetRequiredService<RetryPolicy>()));
builder.Services.AddSingleton<IRegulatoryEmailSender?>(_ => smtpOptions.IsConfigured ? new SmtpRegulatoryEmailSender(smtpOptions) : null);
builder.Services.AddSingleton<IRegulatoryAi?>(sp =>
{
    // AI is optional and uses the server's own key; the deterministic analyzer always runs.
    var key = config["Regulatory:Ai:ApiKey"] is { Length: > 0 } k ? k : sp.GetRequiredService<AssistantUsage>().ServerKey;
    if (!config.GetValue("Regulatory:Ai:Enabled", false) || key is null) return null;
    return new ClaudeRegulatoryAi(new Anthropic.AnthropicClient { ApiKey = key }, config["Regulatory:Ai:Model"] ?? "claude-opus-5-5");
});
builder.Services.AddSingleton(sp => new RegulatoryNotifier(sp.GetService<IRegulatoryEmailSender?>(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(sp => new RegulatoryDocumentAnalyzer(sp.GetService<IRegulatoryAi?>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<RegulatoryNotifier>()));
builder.Services.AddSingleton(sp => new RegulatoryMonitor(
    () => new AccAIDbContext(options, new RegulatoryActor("system:monitor")),
    sp.GetRequiredService<IGazetteSource>(), sp.GetRequiredService<RegulatoryDocumentStore>(), sp.GetRequiredService<RegulatoryDocumentAnalyzer>(),
    monitorOptions, sourceOptions, null, sp.GetRequiredService<ILogger<RegulatoryMonitor>>(), sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(sp => new RegulatoryCenterService(
    user => new AccAIDbContext(options, new RegulatoryActor(user)),
    sp.GetRequiredService<RegulatoryMonitor>(), sp.GetRequiredService<RegulatoryDocumentAnalyzer>(), sp.GetRequiredService<RegulatoryDocumentStore>(),
    sp.GetRequiredService<IGazetteSource>(), sourceOptions,
    gitHubOptions.IsConfigured ? new LogicChangePublisher(new HttpClient(), gitHubOptions) : null,
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService<RegulatoryMonitorService>();

var app = builder.Build();
app.Services.GetRequiredService<RegulatoryAccess>().LogDiagnostics(app.Logger);

using (var db = new AccAIDbContext(options))
{
    Database.Migrate(db);
    // The verified static tables become the first versions of the normative rules (once).
    await new RegulatoryRuleEngine(db).SeedBaselineAsync();
    // The shipped nomenclature datasets get their approval records; only the verified baseline is active without approval.
    await new NomenclatureService(db).SyncAsync();
}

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
RegulatoryEndpoints.Map(app);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;

/// <summary>Lets tests start the app with WebApplicationFactory.</summary>
public partial class Program;
