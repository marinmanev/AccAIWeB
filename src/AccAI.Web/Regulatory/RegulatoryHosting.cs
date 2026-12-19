using System.Threading.Channels;
using AccAI.Data;
using AccAI.Data.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web.Regulatory;

public enum RegulatoryAccessResult { Allowed, NotConfigured, NotSignedIn, NotListed }

/// <summary>
/// Who may open /admin/regulatory-center: the e-mail addresses (user names) listed in Regulatory:Administrators.
/// These are the server's responsible persons, not office administrators. There is no fallback: an empty list
/// means nobody has access, never "every signed-in user". The list comes from deployment configuration
/// (environment variable, secrets or a server-only settings file), never from the repository.
/// Accepted forms: an array (Regulatory__Administrators__0=a@x.bg) or one value separated by , or ;
/// (Regulatory__Administrators=a@x.bg;b@y.bg).
/// </summary>
public sealed class RegulatoryAccess
{
    private readonly HashSet<string> _admins = new(StringComparer.OrdinalIgnoreCase);

    public RegulatoryAccess(IConfiguration config)
    {
        var section = config.GetSection("Regulatory:Administrators");
        var values = section.GetChildren().Select(c => c.Value).ToList();
        if (!string.IsNullOrWhiteSpace(section.Value)) values.Add(section.Value);
        foreach (var entry in values.Where(v => v is not null).SelectMany(v => v!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (LooksLikeEmail(entry)) _admins.Add(entry);
            else InvalidEntries.Add(entry);
        }
    }

    public bool IsConfigured => _admins.Count > 0;
    public int Count => _admins.Count;
    /// <summary>Entries that are not e-mail addresses; they are ignored and reported at start-up.</summary>
    public List<string> InvalidEntries { get; } = [];

    public RegulatoryAccessResult Check(string? userName) =>
        !IsConfigured ? RegulatoryAccessResult.NotConfigured
        : string.IsNullOrWhiteSpace(userName) ? RegulatoryAccessResult.NotSignedIn
        : _admins.Contains(userName.Trim()) ? RegulatoryAccessResult.Allowed
        : RegulatoryAccessResult.NotListed;

    public bool IsAdministrator(string? userName) => Check(userName) == RegulatoryAccessResult.Allowed;

    public static string Explain(RegulatoryAccessResult result) => result switch
    {
        RegulatoryAccessResult.NotConfigured =>
            "Няма конфигуриран администратор на нормативния център: настройката Regulatory:Administrators е празна. " +
            "Собственикът на сървъра трябва да добави имейлите на отговорните лица (например променлива на средата " +
            "Regulatory__Administrators=ime@firma.bg) и да рестартира приложението.",
        RegulatoryAccessResult.NotSignedIn => "Влезте в системата.",
        RegulatoryAccessResult.NotListed => "Вашият потребител не е в списъка Regulatory:Administrators.",
        _ => "",
    };

    /// <summary>Start-up diagnostics: an error when nobody is configured, a warning for ignored entries.</summary>
    public void LogDiagnostics(ILogger log)
    {
        if (!IsConfigured)
            log.LogError("Regulatory Intelligence Center: no administrator configured (Regulatory:Administrators is empty). " +
                         "Nobody can open /admin/regulatory-center or approve rule changes until the server owner sets it.");
        else
            log.LogInformation("Regulatory Intelligence Center: {Count} administrator(s) configured.", Count);
        foreach (var bad in InvalidEntries)
            log.LogWarning("Regulatory:Administrators entry ignored because it is not an e-mail address: {Entry}", bad);
    }

    private static bool LooksLikeEmail(string s) =>
        s.Length <= 254 && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[^@\s]+@[^@\s]+\.[^@\s]+$");
}

/// <summary>The regulatory services act without an office: the tables are global. Never used for client data.</summary>
public sealed class RegulatoryActor(string userName) : ICurrentUser
{
    public string UserName { get; } = userName;
    public int? OfficeId => null;
}

/// <summary>Lets an administrator start a check now; the background service picks it up.</summary>
public sealed class RegulatoryMonitorTrigger
{
    private readonly Channel<string> _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest });
    public ChannelReader<string> Reader => _channel.Reader;
    public bool Request(string userName) => _channel.Writer.TryWrite(userName);
}

/// <summary>
/// Checks the official sources on a schedule (and on request), and activates approved rule versions whose
/// activation date has come. A failed pass is logged and the next one runs as planned, so a site that is down
/// for a while does not stop the monitoring.
/// </summary>
public sealed class RegulatoryMonitorService(
    RegulatoryMonitor monitor,
    RegulatoryMonitorTrigger trigger,
    RegulatoryMonitorOptions options,
    DbContextOptions<AccAIDbContext> dbOptions,
    TimeProvider clock,
    ILogger<RegulatoryMonitorService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            log.LogInformation("Regulatory monitor is disabled (Regulatory:Monitor:Enabled=false); manual checks still work from the admin page.");
        }
        try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, options.InitialDelaySeconds)), stoppingToken); }
        catch (OperationCanceledException) { return; }

        var interval = TimeSpan.FromMinutes(Math.Max(5, options.IntervalMinutes));
        var next = DateTimeOffset.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            string? manualBy = null;
            var wait = next - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(wait);
                try { manualBy = await trigger.Reader.ReadAsync(timeout.Token); }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
                catch (OperationCanceledException) { return; }
            }
            if (manualBy is not null || options.Enabled)
            try
            {
                await monitor.RunOnceAsync(manualBy is null ? "Scheduled" : "Manual", manualBy, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Regulatory monitor pass failed; the next pass runs as scheduled."); }

            try
            {
                await using var db = new AccAIDbContext(dbOptions, new RegulatoryActor("system:scheduler"));
                var activated = await new RegulatoryRuleEngine(db, clock).ActivateDueAsync(DateOnly.FromDateTime(clock.GetLocalNow().DateTime), ct: stoppingToken);
                if (activated.Count > 0) log.LogInformation("Activated {Count} approved rule versions.", activated.Count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Scheduled activation of approved rules failed."); }

            if (manualBy is null) next = DateTimeOffset.UtcNow + interval;
        }
    }
}
