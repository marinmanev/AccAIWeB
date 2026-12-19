using System.Threading.Channels;
using AccAI.Data;
using AccAI.Data.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web.Regulatory;

/// <summary>Who may open /admin/regulatory-center: user names listed in Regulatory:Administrators (server operators, not office admins).</summary>
public sealed class RegulatoryAccess(IConfiguration config)
{
    private readonly HashSet<string> _admins = new(
        config.GetSection("Regulatory:Administrators").Get<string[]>() ?? [], StringComparer.OrdinalIgnoreCase);

    public bool IsConfigured => _admins.Count > 0;
    public bool IsAdministrator(string? userName) => userName is not null && _admins.Contains(userName);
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
