using AccAI.Core.Nomenclatures;
using AccAI.Core.Payroll;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Regulatory;

/// <summary>
/// Approval of the shipped nomenclature and normative-table datasets in this installation. The datasets themselves
/// are files in the release (never downloaded at start-up). The verified baseline of a release is registered as active
/// once; any other dataset file (a new version, or a changed file) waits for a responsible person's approval, which
/// is written to the regulatory journal. Calculations use only active datasets.
/// </summary>
public sealed class NomenclatureService(AccAIDbContext db, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public const string BaselineActor = "Базови данни (официални номенклатури, импорт от 19.12.2026)";

    private static int CountOf(DatasetManifest m) => m.Kind switch
    {
        NomenclatureCatalog.KidKind => NomenclatureCatalog.KidVersions.First(k => k.Manifest == m).Items.Count,
        NomenclatureCatalog.NkpdKind => NomenclatureCatalog.NkpdVersions.First(k => k.Manifest == m).Items.Count,
        _ => NomenclatureCatalog.SocialSecurityActs.First(a => a.Manifest == m) is var a
            ? a.MinimumIncome.Sum(t => t.Rows.Count) + a.AccidentRates.Sum(t => t.Rows.Count) : 0,
    };

    /// <summary>Registers every shipped dataset that has no approval record yet. Returns how many were added.</summary>
    public async Task<int> SyncAsync(CancellationToken ct = default)
    {
        var known = await db.NomenclatureDatasets.Select(d => d.DatasetSha256).ToListAsync(ct);
        var added = 0;
        foreach (var m in NomenclatureCatalog.Manifests.Where(m => !known.Contains(m.DatasetSha256)))
        {
            var baseline = NomenclatureBaseline.IsBaseline(m);
            var now = _clock.GetUtcNow().UtcDateTime;
            var row = new NomenclatureDataset
            {
                Kind = m.Kind, Version = m.Version, ResourceName = m.ResourceName, DatasetSha256 = m.DatasetSha256,
                SourceUrl = m.SourceUrl, OriginalFileName = m.OriginalFileName, OriginalSha256 = m.OriginalSha256,
                ValidFrom = m.ValidFrom, ValidTo = m.ValidTo, ImportedAt = m.ImportedAt, ItemCount = CountOf(m),
                Status = baseline ? NomenclatureDatasetStatus.Active : NomenclatureDatasetStatus.PendingApproval,
                RegisteredAt = now, ApprovedBy = baseline ? BaselineActor : null, ApprovedAt = baseline ? now : null,
            };
            db.NomenclatureDatasets.Add(row);
            await RegulatoryJournal.AddAsync(db, baseline ? BaselineActor : "system", baseline ? "NomenclatureBaselineRegistered" : "NomenclatureDatasetRegistered",
                nameof(NomenclatureDataset), m.DatasetSha256, new { m.Kind, m.Version, m.SourceUrl, m.OriginalFileName, m.OriginalSha256, row.ItemCount }, ct);
            added++;
        }
        if (added > 0) await db.SaveChangesAsync(ct);
        return added;
    }

    public Task<List<NomenclatureDataset>> ListAsync(CancellationToken ct = default) =>
        db.NomenclatureDatasets.AsNoTracking().OrderBy(d => d.Kind).ThenBy(d => d.ValidFrom).ToListAsync(ct);

    /// <summary>
    /// Approves a dataset version. The approver confirms having compared the original file's SHA-256 with the file
    /// published at the official source.
    /// </summary>
    public async Task ApproveAsync(int id, string approver, bool confirmedOriginalHash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(approver)) throw new InvalidOperationException("Посочете кой одобрява справочника.");
        if (!confirmedOriginalHash)
            throw new InvalidOperationException("Потвърдете, че SHA-256 на оригиналния файл съвпада с файла от официалния източник.");
        var d = await db.NomenclatureDatasets.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        if (d.Status == NomenclatureDatasetStatus.Active) return;
        // The file the approver confirms must still be the file shipped with this release: a record whose hash no longer
        // matches any shipped dataset (changed or removed file) cannot be activated.
        if (NomenclatureCatalog.Manifests.All(m => m.DatasetSha256 != d.DatasetSha256))
            throw new InvalidOperationException($"Справочникът {d.Kind} ({d.Version}) с SHA-256 {d.DatasetSha256} не е сред файловете на тази версия на AccAI и не може да бъде одобрен.");
        var now = _clock.GetUtcNow().UtcDateTime;
        var by = approver.Trim();
        // One conditional UPDATE: of two approvals running at the same time (two offices, two browser tabs) only one changes
        // the row, and only that one writes the journal entry.
        var changed = await db.NomenclatureDatasets.Where(x => x.Id == id && x.Status != NomenclatureDatasetStatus.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, NomenclatureDatasetStatus.Active).SetProperty(x => x.ApprovedBy, by)
                .SetProperty(x => x.ApprovedAt, now).SetProperty(x => x.StatusReason, (string?)null), ct);
        if (changed == 0) return;
        await RegulatoryJournal.AddAsync(db, by, "NomenclatureDatasetApproved", nameof(NomenclatureDataset), d.DatasetSha256,
            new { d.Kind, d.Version, d.OriginalSha256, PreviousStatus = d.Status.ToString() }, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task RejectAsync(int id, string actor, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Посочете причината.");
        if (string.IsNullOrWhiteSpace(actor)) throw new InvalidOperationException("Посочете кой отхвърля справочника.");
        var d = await db.NomenclatureDatasets.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var why = reason.Trim();
        var changed = await db.NomenclatureDatasets.Where(x => x.Id == id && x.Status != NomenclatureDatasetStatus.Rejected)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, NomenclatureDatasetStatus.Rejected).SetProperty(x => x.StatusReason, why), ct);
        if (changed == 0) return;
        await RegulatoryJournal.AddAsync(db, actor.Trim(), "NomenclatureDatasetRejected", nameof(NomenclatureDataset), d.DatasetSha256,
            new { d.Kind, d.Version, reason = why, PreviousStatus = d.Status.ToString() }, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The datasets a payroll for the date needs (КИД, НКПД, ЗБДОО tables), with their approval. Returns the reasons
    /// why the calculation must stop; an empty list means every needed dataset is loaded and active.
    /// </summary>
    public async Task<List<string>> PayrollBlockersAsync(DateOnly date, CancellationToken ct = default)
    {
        if (db.OfficeId is null && !await db.NomenclatureDatasets.AnyAsync(ct)) await SyncAsync(ct);
        var rows = await db.NomenclatureDatasets.AsNoTracking().ToListAsync(ct);
        var errors = new List<string>();
        void Need(DatasetManifest? m, string what)
        {
            if (m is null) { errors.Add(NomenclatureCatalog.Missing(what, date).Message); return; }
            var row = rows.FirstOrDefault(r => r.DatasetSha256 == m.DatasetSha256);
            if (row is not { Status: NomenclatureDatasetStatus.Active })
                errors.Add($"Справочникът „{what}“ ({m.Version}) не е одобрен в тази инсталация (Regulatory Intelligence Center → Номенклатури).");
        }
        void NeedFor(Func<DatasetManifest?> find, string what)
        {
            try { Need(find(), what); } catch (RegulatoryDataMissingException ex) { errors.Add(ex.Message); }
        }
        NeedFor(() => NomenclatureCatalog.KidFor(date)?.Manifest, "КИД-2025");
        NeedFor(() => NomenclatureCatalog.NkpdFor(date)?.Manifest, "НКПД-2011");
        NeedFor(() => NomenclatureCatalog.SocialSecurityActFor(date)?.Manifest, "Закон за бюджета на ДОО (минимални осигурителни доходи и ТЗПБ)");
        return errors;
    }

    /// <summary>Throws <see cref="RegulatoryDataMissingException"/> when a dataset needed for the date is missing or not approved.</summary>
    public async Task EnsurePayrollDatasetsAsync(DateOnly date, CancellationToken ct = default)
    {
        var errors = await PayrollBlockersAsync(date, ct);
        if (errors.Count > 0) throw new RegulatoryDataMissingException(string.Join(" ", errors));
    }
}
