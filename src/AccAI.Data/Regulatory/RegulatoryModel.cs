using AccAI.Core.Nomenclatures;
using AccAI.Core.Regulatory;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>
/// Model and write rules of the regulatory tables. They are global: no office owns them. Office contexts may read
/// them (the law is public) but never write. Nothing is deleted; journal entries are never changed; a rule version's
/// values are never changed after it is created, only its approval fields.
/// </summary>
internal static class RegulatoryModel
{
    private static readonly HashSet<string> RuleLifecycleFields =
    [
        nameof(RegulatoryRule.ApprovalStatus), nameof(RegulatoryRule.ApprovedBy), nameof(RegulatoryRule.ApprovedAt),
        nameof(RegulatoryRule.ActivationDate), nameof(RegulatoryRule.ActivatedAt), nameof(RegulatoryRule.StatusReason),
    ];

    private static readonly HashSet<string> DocumentImmutableFields =
    [
        nameof(RegulatoryDocument.Sha256), nameof(RegulatoryDocument.StoragePath), nameof(RegulatoryDocument.SourceUrl),
        nameof(RegulatoryDocument.SizeBytes), nameof(RegulatoryDocument.DownloadedAt), nameof(RegulatoryDocument.Version),
    ];

    public static bool IsRegulatory(object entity) => entity is RegulatoryRule or GazetteIssue or RegulatoryDocument or
        RegulatoryMonitorRun or RegulatoryAnalysis or RegulatoryFinding or RegulatoryChangeProposal or RegulatoryAffectedModule or
        RegulatoryNotification or RegulatoryJournalEntry or RegulatorySourceState or NomenclatureDataset;

    public static void Configure(ModelBuilder b)
    {
        b.Entity<RegulatoryRule>(e =>
        {
            e.HasIndex(r => new { r.RuleCode, r.Version }).IsUnique();
            e.HasIndex(r => new { r.RuleCode, r.ApprovalStatus, r.ValidFrom });
            e.Property(r => r.RuleCode).HasMaxLength(80);
            e.Property(r => r.Unit).HasMaxLength(20);
            e.Property(r => r.SourceHash).HasMaxLength(64);
        });
        b.Entity<GazetteIssue>(e =>
        {
            e.HasIndex(i => new { i.Year, i.Number }).IsUnique();
        });
        b.Entity<RegulatoryDocument>(e =>
        {
            e.HasIndex(d => d.Sha256).IsUnique();
            e.HasIndex(d => new { d.ExternalId, d.Version });
            e.Property(d => d.Sha256).HasMaxLength(64);
            e.HasOne<GazetteIssue>().WithMany().HasForeignKey(d => d.GazetteIssueId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<RegulatoryDocument>().WithMany().HasForeignKey(d => d.PreviousVersionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<RegulatoryDocument>().WithMany().HasForeignKey(d => d.DuplicateOfId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<RegulatoryDocument>().Ignore(d => d.IsSourceVerified);
        b.Entity<RegulatorySourceState>(e =>
        {
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(500);
        });
        b.Entity<RegulatoryMonitorRun>().HasIndex(r => r.StartedAt);
        b.Entity<RegulatoryAnalysis>(e =>
        {
            e.HasIndex(a => a.DocumentId);
            e.HasOne<RegulatoryDocument>().WithMany().HasForeignKey(a => a.DocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(a => a.Findings).WithOne().HasForeignKey(f => f.AnalysisId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<RegulatoryChangeProposal>(e =>
        {
            e.HasIndex(p => new { p.Status, p.CreatedAt });
            e.HasOne<RegulatoryDocument>().WithMany().HasForeignKey(p => p.DocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<RegulatoryAnalysis>().WithMany().HasForeignKey(p => p.AnalysisId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<RegulatoryRule>().WithMany().HasForeignKey(p => p.ProposedRuleId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(p => p.AffectedModules).WithOne().HasForeignKey(m => m.ProposalId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<RegulatoryNotification>().HasIndex(n => new { n.ReadAt, n.CreatedAt });
        b.Entity<NomenclatureDataset>(e =>
        {
            e.HasIndex(d => d.DatasetSha256).IsUnique();
            e.HasIndex(d => new { d.Kind, d.Status });
            e.Property(d => d.Kind).HasMaxLength(20);
            e.Property(d => d.DatasetSha256).HasMaxLength(64);
            e.Property(d => d.OriginalSha256).HasMaxLength(64);
        });
        b.Entity<RegulatoryJournalEntry>(e =>
        {
            e.HasIndex(j => j.TimestampUtc);
            e.Property(j => j.Hash).HasMaxLength(64);
            e.Property(j => j.PreviousHash).HasMaxLength(64);
        });
    }

    public static void Guard(AccAIDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        foreach (var e in db.ChangeTracker.Entries())
        {
            if (e.State is EntityState.Unchanged or EntityState.Detached || !IsRegulatory(e.Entity)) continue;
            if (db.OfficeId is not null)
                throw new InvalidOperationException("Нормативните данни се променят само от Regulatory Intelligence Center на сървъра.");
            if (e.State == EntityState.Deleted)
                throw new InvalidOperationException("Нормативните записи, документи и журналът не се изтриват.");
            if (e.State != EntityState.Modified) continue;
            switch (e.Entity)
            {
                case NomenclatureDataset:
                    var dChanged = e.Properties.Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)).Select(p => p.Metadata.Name);
                    if (dChanged.Any(n => n is not (nameof(NomenclatureDataset.Status) or nameof(NomenclatureDataset.ApprovedBy) or
                                                    nameof(NomenclatureDataset.ApprovedAt) or nameof(NomenclatureDataset.StatusReason))))
                        throw new InvalidOperationException("Данните за версията на справочник не се редактират; променя се само одобрението.");
                    break;
                case RegulatoryJournalEntry:
                    throw new InvalidOperationException("Журналът на нормативните промени не може да се променя.");
                case RegulatoryRule:
                    var changed = e.Properties.Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)).Select(p => p.Metadata.Name).ToList();
                    var forbidden = changed.Where(n => !RuleLifecycleFields.Contains(n)).ToList();
                    if (forbidden.Count > 0)
                        throw new InvalidOperationException(
                            $"Стойностите на версия на нормативно правило не се редактират ({string.Join(", ", forbidden)}). Създайте нова версия.");
                    break;
                case RegulatoryDocument:
                    if (e.Properties.Any(p => p.IsModified && DocumentImmutableFields.Contains(p.Metadata.Name) && !Equals(p.OriginalValue, p.CurrentValue)))
                        throw new InvalidOperationException("Оригиналният документ, неговият хеш и адрес не се променят.");
                    break;
                case RegulatoryFinding f:
                    var fChanged = e.Properties.Where(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)).Select(p => p.Metadata.Name);
                    if (fChanged.Any(n => n != nameof(RegulatoryFinding.Verification)))
                        throw new InvalidOperationException("Извлечените откъси не се редактират; отбележете само проверката им.");
                    break;
            }
        }
    }
}
