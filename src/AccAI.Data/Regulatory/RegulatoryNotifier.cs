using System.Net.Mail;
using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>Optional e-mail for regulatory notices. Not configured: notices stay in the app only.</summary>
public interface IRegulatoryEmailSender
{
    Task SendAsync(string subject, string body, CancellationToken ct);
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
    public List<string> To { get; set; } = [];
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From) && To.Count > 0;
}

/// <summary>Sends notices through the server's own SMTP account (no paid service).</summary>
public sealed class SmtpRegulatoryEmailSender(SmtpOptions options) : IRegulatoryEmailSender
{
    public async Task SendAsync(string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.EnableSsl };
        if (!string.IsNullOrWhiteSpace(options.UserName))
            client.Credentials = new System.Net.NetworkCredential(options.UserName, options.Password);
        using var message = new MailMessage { From = new MailAddress(options.From!), Subject = subject, Body = body };
        foreach (var to in options.To) message.To.Add(to);
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>Creates the in-app notice for a new change (shown on the dashboard and at the next sign-in) and e-mails it when configured.</summary>
public sealed class RegulatoryNotifier(IRegulatoryEmailSender? email = null, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<RegulatoryNotification> NotifyAsync(AccAIDbContext db, RegulatoryDocument doc, RegulatoryAnalysis analysis,
        IReadOnlyList<RegulatoryChangeProposal> proposals, string gazette, string actor, CancellationToken ct)
    {
        var modules = proposals.SelectMany(p => p.AffectedModules).Select(m => RegulatoryAreaMap.Label(m.Module)).Distinct().ToList();
        var essence = string.Join("; ", proposals.Select(p => p.Title).Take(5));
        var n = new RegulatoryNotification
        {
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            Title = $"Нормативна промяна: {Cut(analysis.ActTitle, 200)}",
            LawName = Cut(analysis.ActTitle, 500),
            GazetteIssue = gazette,
            Essence = Cut(essence, 2000),
            Modules = string.Join(", ", modules),
            EffectiveDate = analysis.EffectiveDate,
            NeedsApproval = proposals.Any(p => p.Status is not (RegulatoryApprovalStatus.Active or RegulatoryApprovalStatus.Rejected)),
            ProposalId = proposals[0].Id,
            DocumentId = doc.Id,
        };
        return await NotifyAsync(db, n, doc, actor, ct);
    }

    /// <summary>Stores a notification (shown in the app and at the next sign-in), journals it and e-mails it when SMTP is configured.</summary>
    public async Task<RegulatoryNotification> NotifyAsync(AccAIDbContext db, RegulatoryNotification n, RegulatoryDocument? doc, string actor, CancellationToken ct)
    {
        db.RegulatoryNotifications.Add(n);
        await db.SaveChangesAsync(ct);
        await RegulatoryJournal.AddAsync(db, actor, "NotificationCreated", nameof(RegulatoryNotification), n.Id, new { n.Title, n.GazetteIssue, n.Modules }, ct);
        await db.SaveChangesAsync(ct);

        if (email is not null)
        {
            try
            {
                await email.SendAsync(n.Title, Body(n, doc), ct);
                n.EmailedAt = _clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception e) when (e is SmtpException or InvalidOperationException or IOException or FormatException)
            {
                await RegulatoryJournal.AddAsync(db, actor, "NotificationEmailFailed", nameof(RegulatoryNotification), n.Id, new { error = e.Message }, ct);
                await db.SaveChangesAsync(ct);
            }
        }
        return n;
    }

    public static string Body(RegulatoryNotification n, RegulatoryDocument? doc) => $"""
        Изменен акт: {n.LawName}
        Брой на ДВ: {(n.GazetteIssue.Length > 0 ? n.GazetteIssue : "—")}
        Съществена промяна: {n.Essence}
        Засегнати модули: {(n.Modules.Length > 0 ? n.Modules : "—")}
        Влиза в сила: {(n.EffectiveDate is null ? "не е установено – нужна е правна проверка" : n.EffectiveDate.Value.ToString("dd.MM.yyyy"))}
        Нужно одобрение: {(n.NeedsApproval ? "да" : "не")}
        Оригинал: {(doc is null ? "—" : $"{doc.SourceUrl} (SHA-256 {doc.Sha256})")}

        Прегледайте промяната в /admin/regulatory-center. Нищо не се активира без одобрение.
        """;

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
