using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>Writes the append-only, hash-chained journal of regulatory events and checks that the chain is intact.</summary>
public static class RegulatoryJournal
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Adds an entry to the context; it is saved with the caller's next SaveChanges, inside the caller's transaction.
    /// The previous hash is read from the database plus the entries already added in this context.
    /// </summary>
    public static async Task AddAsync(AccAIDbContext db, string actor, string action, string entityType, object entityId, object? details, CancellationToken ct = default)
    {
        var pending = db.ChangeTracker.Entries<RegulatoryJournalEntry>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var previous = pending.Count > 0
            ? pending[^1].Hash
            : await db.RegulatoryJournal.OrderByDescending(j => j.Id).Select(j => j.Hash).FirstOrDefaultAsync(ct) ?? "";
        var entry = new RegulatoryJournalEntry
        {
            // Whole milliseconds, so the value reads back identically from SQLite and PostgreSQL (microsecond precision).
            TimestampUtc = new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc),
            Actor = actor,
            Action = action,
            EntityType = entityType,
            EntityId = entityId.ToString() ?? "",
            Details = details is null ? "" : details as string ?? JsonSerializer.Serialize(details, Json),
            PreviousHash = previous,
        };
        entry.Hash = HashOf(entry);
        db.RegulatoryJournal.Add(entry);
    }

    public static string HashOf(RegulatoryJournalEntry e)
    {
        var text = string.Join("\u001f", e.PreviousHash, e.TimestampUtc.ToUniversalTime().ToString("O"), e.Actor, e.Action, e.EntityType, e.EntityId, e.Details);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    /// <summary>Returns the id of the first entry whose hash or link is wrong, or null when the chain is intact.</summary>
    public static async Task<long?> FirstBrokenEntryAsync(AccAIDbContext db, CancellationToken ct = default)
    {
        var previous = "";
        await foreach (var e in db.RegulatoryJournal.AsNoTracking().OrderBy(j => j.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (e.PreviousHash != previous || HashOf(e) != e.Hash) return e.Id;
            previous = e.Hash;
        }
        return null;
    }
}
