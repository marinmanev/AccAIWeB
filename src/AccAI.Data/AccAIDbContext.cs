using System.Text.Json;
using AccAI.Core.Entities;
using AccAI.Core.Regulatory;
using AccAI.Data.Regulatory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AccAI.Data;

/// <summary>Who is signed in. The app sets it after login; audit entries use it.</summary>
public interface ICurrentUser
{
    string UserName { get; }

    /// <summary>
    /// The signed-in user's office. When set, the context only sees and only writes that office's
    /// companies, users and books. Null means no office scoping (tests, migrations, admin tools).
    /// </summary>
    int? OfficeId => null;
}

public sealed class SystemUser : ICurrentUser
{
    public string UserName => "system";
}

public class AccAIDbContext(DbContextOptions<AccAIDbContext> options, ICurrentUser? currentUser = null) : DbContext(options)
{
    private readonly ICurrentUser _user = currentUser ?? new SystemUser();

    public DbSet<Office> Offices => Set<Office>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();
    public DbSet<User> Users => Set<User>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentLine> DocumentLines => Set<DocumentLine>();
    public DbSet<VatTurnoverAdjustment> VatTurnoverAdjustments => Set<VatTurnoverAdjustment>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<DepreciationRun> DepreciationRuns => Set<DepreciationRun>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<VatReturn> VatReturns => Set<VatReturn>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<Payslip> Payslips => Set<Payslip>();
    public DbSet<TaxLossCarryForward> TaxLossCarryForwards => Set<TaxLossCarryForward>();
    public DbSet<TaxLossApplication> TaxLossApplications => Set<TaxLossApplication>();
    public DbSet<TaxResearchDevelopmentExpense> TaxResearchDevelopmentExpenses => Set<TaxResearchDevelopmentExpense>();
    public DbSet<TaxDifference> TaxDifferences => Set<TaxDifference>();
    public DbSet<TaxDifferenceReversal> TaxDifferenceReversals => Set<TaxDifferenceReversal>();
    public DbSet<RetentionRecord> RetentionRecords => Set<RetentionRecord>();

    // Regulatory Intelligence Center: global (not per office), written only by the server's regulatory services.
    public DbSet<RegulatoryRule> RegulatoryRules => Set<RegulatoryRule>();
    public DbSet<GazetteIssue> GazetteIssues => Set<GazetteIssue>();
    public DbSet<RegulatoryDocument> RegulatoryDocuments => Set<RegulatoryDocument>();
    public DbSet<RegulatoryMonitorRun> RegulatoryMonitorRuns => Set<RegulatoryMonitorRun>();
    public DbSet<RegulatoryAnalysis> RegulatoryAnalyses => Set<RegulatoryAnalysis>();
    public DbSet<RegulatoryFinding> RegulatoryFindings => Set<RegulatoryFinding>();
    public DbSet<RegulatoryChangeProposal> RegulatoryChangeProposals => Set<RegulatoryChangeProposal>();
    public DbSet<RegulatoryAffectedModule> RegulatoryAffectedModules => Set<RegulatoryAffectedModule>();
    public DbSet<RegulatoryNotification> RegulatoryNotifications => Set<RegulatoryNotification>();
    public DbSet<RegulatoryJournalEntry> RegulatoryJournal => Set<RegulatoryJournalEntry>();
    public DbSet<RegulatorySourceState> RegulatorySourceStates => Set<RegulatorySourceState>();
    public DbSet<AccAI.Core.Nomenclatures.NomenclatureDataset> NomenclatureDatasets => Set<AccAI.Core.Nomenclatures.NomenclatureDataset>();

    public string CurrentUserName => _user.UserName;

    /// <summary>The office this context is scoped to, or null for no scoping. Read by the query filters on every query.</summary>
    public int? OfficeId => _user.OfficeId;

    /// <summary>Entities that belong to one company through an int CompanyId column.</summary>
    private static readonly Type[] CompanyOwned =
    [
        typeof(FiscalYear), typeof(Account), typeof(Contact), typeof(JournalEntry), typeof(Document),
        typeof(VatTurnoverAdjustment),
        typeof(Item), typeof(Warehouse), typeof(StockMovement), typeof(FixedAsset), typeof(DepreciationRun),
        typeof(Payment), typeof(VatReturn), typeof(Employee), typeof(PayrollRun),
        typeof(TaxLossCarryForward), typeof(TaxLossApplication),
        typeof(TaxResearchDevelopmentExpense),
        typeof(TaxDifference), typeof(TaxDifferenceReversal), typeof(RetentionRecord),
    ];

    /// <summary>All stored times are UTC. Values read back from SQLite (for example from an
    /// .accai file) have no kind, and PostgreSQL refuses those, so mark them UTC.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<DateTime>().HaveConversion<UtcConverter>();
    }

    private sealed class UtcConverter : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>
    {
        public UtcConverter() : base(v => Utc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
        private static DateTime Utc(DateTime v) =>
            v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Company>().HasIndex(c => new { c.OfficeId, c.Eik }).IsUnique();
        b.Entity<Company>().HasOne<Office>().WithMany().HasForeignKey(c => c.OfficeId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<User>().HasOne<Office>().WithMany().HasForeignKey(u => u.OfficeId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<AuditEntry>().HasIndex(a => new { a.OfficeId, a.TimestampUtc });

        // Office walls: with an office set, every query sees only that office's rows.
        b.Entity<Office>().HasQueryFilter(o => OfficeId == null || o.Id == OfficeId);
        b.Entity<Company>().HasQueryFilter(c => OfficeId == null || c.OfficeId == OfficeId);
        b.Entity<User>().HasQueryFilter(u => OfficeId == null || u.OfficeId == OfficeId);
        b.Entity<AuditEntry>().HasQueryFilter(a => OfficeId == null || a.OfficeId == OfficeId);
        var apply = typeof(AccAIDbContext).GetMethod(nameof(ApplyCompanyFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var t in CompanyOwned) apply.MakeGenericMethod(t).Invoke(this, [b]);
        // Lines and other child rows have no CompanyId; they follow their parent's company.
        b.Entity<JournalLine>().HasQueryFilter(l => OfficeId == null ||
            JournalEntries.Any(j => j.Id == l.JournalEntryId && Companies.Any(c => c.Id == j.CompanyId && c.OfficeId == OfficeId)));
        b.Entity<DocumentLine>().HasQueryFilter(l => OfficeId == null ||
            Documents.Any(d => d.Id == l.DocumentId && Companies.Any(c => c.Id == d.CompanyId && c.OfficeId == OfficeId)));
        b.Entity<PaymentAllocation>().HasQueryFilter(a => OfficeId == null ||
            Payments.Any(p => p.Id == a.PaymentId && Companies.Any(c => c.Id == p.CompanyId && c.OfficeId == OfficeId)));
        b.Entity<Payslip>().HasQueryFilter(p => OfficeId == null ||
            PayrollRuns.Any(r => r.Id == p.PayrollRunId && Companies.Any(c => c.Id == r.CompanyId && c.OfficeId == OfficeId)));
        b.Entity<Absence>().HasQueryFilter(a => OfficeId == null ||
            Employees.Any(e => e.Id == a.EmployeeId && Companies.Any(c => c.Id == e.CompanyId && c.OfficeId == OfficeId)));

        b.Entity<FiscalYear>().HasIndex(f => new { f.CompanyId, f.Year }).IsUnique();
        b.Entity<User>().HasIndex(u => u.UserName).IsUnique();
        b.Entity<AuditEntry>().HasIndex(a => new { a.CompanyId, a.TimestampUtc });

        b.Entity<Account>().HasIndex(a => new { a.CompanyId, a.Code }).IsUnique();
        b.Entity<Account>().HasOne(a => a.Parent).WithMany().HasForeignKey(a => a.ParentId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Contact>().HasIndex(c => new { c.CompanyId, c.Eik });

        b.Entity<JournalEntry>().HasIndex(e => new { e.FiscalYearId, e.Number }).IsUnique();
        b.Entity<JournalEntry>().HasIndex(e => new { e.CompanyId, e.Date });
        b.Entity<JournalEntry>().Ignore(e => e.TotalDebit).Ignore(e => e.TotalCredit);
        b.Entity<JournalEntry>().HasMany(e => e.Lines).WithOne().HasForeignKey(l => l.JournalEntryId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<JournalLine>().HasOne(l => l.Account).WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<JournalLine>().HasOne(l => l.Contact).WithMany().HasForeignKey(l => l.ContactId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Document>().HasIndex(d => new { d.CompanyId, d.Direction, d.Type, d.Number });
        b.Entity<Document>().HasIndex(d => new { d.CompanyId, d.Number })
            .HasDatabaseName("IX_Documents_CompanyId_Number_Sales")
            .IsUnique()
            .HasFilter("\"Direction\" = 0 AND \"Type\" <> 3 AND \"Number\" <> ''");
        b.Entity<Document>().HasIndex(d => new { d.CompanyId, d.TaxEventDate });
        b.Entity<VatTurnoverAdjustment>().HasIndex(x => new { x.CompanyId, x.Date });
        b.Entity<Document>().Ignore(d => d.Sign);
        b.Entity<Document>().HasOne(d => d.Contact).WithMany().HasForeignKey(d => d.ContactId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Document>().HasMany(d => d.Lines).WithOne().HasForeignKey(l => l.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<DocumentLine>().HasOne(l => l.Account).WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Payment>().HasIndex(p => new { p.CompanyId, p.Date });
        b.Entity<Payment>().HasIndex(p => new { p.CompanyId, p.BankTransactionId });
        b.Entity<Payment>().HasOne(p => p.MoneyAccount).WithMany().HasForeignKey(p => p.MoneyAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Payment>().HasOne(p => p.CounterAccount).WithMany().HasForeignKey(p => p.CounterAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Payment>().HasOne(p => p.Contact).WithMany().HasForeignKey(p => p.ContactId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Payment>().HasMany(p => p.Allocations).WithOne().HasForeignKey(a => a.PaymentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<PaymentAllocation>().HasOne(a => a.Document).WithMany().HasForeignKey(a => a.DocumentId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Item>().HasIndex(i => new { i.CompanyId, i.Code }).IsUnique();
        b.Entity<Item>().Ignore(i => i.IsStocked);
        b.Entity<StockMovement>().HasIndex(m => new { m.CompanyId, m.ItemId, m.WarehouseId, m.Date });
        b.Entity<StockMovement>().HasOne(m => m.Item).WithMany().HasForeignKey(m => m.ItemId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockMovement>().HasOne(m => m.Warehouse).WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DocumentLine>().HasOne<Item>().WithMany().HasForeignKey(l => l.ItemId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<FixedAsset>().HasIndex(a => new { a.CompanyId, a.Code }).IsUnique();
        b.Entity<FixedAsset>().HasOne(a => a.AssetAccount).WithMany().HasForeignKey(a => a.AssetAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<FixedAsset>().HasOne<Account>().WithMany().HasForeignKey(a => a.AccumulatedAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<FixedAsset>().HasOne<Account>().WithMany().HasForeignKey(a => a.ExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<DepreciationRun>().HasIndex(r => new { r.CompanyId, r.Year, r.Month }).IsUnique();
        b.Entity<VatReturn>().HasIndex(r => new { r.CompanyId, r.Year, r.Month }).IsUnique();
        b.Entity<TaxLossCarryForward>().HasIndex(l => new { l.CompanyId, l.OriginYear }).IsUnique();
        b.Entity<TaxLossApplication>().HasIndex(l => new { l.CompanyId, l.Year, l.TaxLossCarryForwardId }).IsUnique();
        b.Entity<TaxLossApplication>().HasOne<TaxLossCarryForward>().WithMany()
            .HasForeignKey(l => l.TaxLossCarryForwardId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<TaxResearchDevelopmentExpense>().HasIndex(x => new { x.CompanyId, x.Year });
        b.Entity<TaxResearchDevelopmentExpense>().Ignore(x => x.QualifiesForArt69Paragraph1);
        b.Entity<TaxDifference>().HasIndex(x => new { x.CompanyId, x.OriginYear });
        b.Entity<TaxDifference>().Property(x => x.Revision).IsConcurrencyToken();
        b.Entity<TaxDifferenceReversal>().HasIndex(x => new { x.CompanyId, x.Year });
        b.Entity<TaxDifferenceReversal>().HasOne<TaxDifference>().WithMany()
            .HasForeignKey(x => x.TaxDifferenceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RetentionRecord>().HasIndex(r => new { r.CompanyId, r.RetentionCategory, r.PeriodYear }).IsUnique();
        b.Entity<Employee>().HasIndex(e => new { e.CompanyId, e.Egn });
        b.Entity<Employee>().Ignore(e => e.FullName);
        b.Entity<Absence>().HasIndex(a => new { a.EmployeeId, a.From });
        b.Entity<PayrollRun>().HasIndex(r => new { r.CompanyId, r.Year, r.Month }).IsUnique();
        b.Entity<Payslip>().HasOne(p => p.Employee).WithMany().HasForeignKey(p => p.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Payslip>().Ignore(p => p.EmployeeContributions);
        b.Entity<Payslip>().Ignore(p => p.EmployerContributions);

        b.Entity<Contact>().Ignore(c => c.IsEu);
        b.Entity<Account>().Ignore(a => a.Section);

        RegulatoryModel.Configure(b);
    }

    private void ApplyCompanyFilter<T>(ModelBuilder b) where T : class =>
        b.Entity<T>().HasQueryFilter(e => OfficeId == null ||
            Set<Company>().Any(c => c.Id == EF.Property<int>(e, "CompanyId") && c.OfficeId == OfficeId));

    /// <summary>
    /// Stamps new rows with the current office and refuses any write that touches another office's data,
    /// so a bug in a service or a forged id from a browser can't cross the wall.
    /// </summary>
    private void GuardOffice()
    {
        if (OfficeId is not int office) return;
        ChangeTracker.DetectChanges();
        var entries = ChangeTracker.Entries().ToList();
        // Keys of every tracked row: those were loaded through the filters or are being added now.
        var tracked = new HashSet<(IEntityType, object)>();
        foreach (var t in entries)
            if (t.Metadata.FindPrimaryKey() is { Properties.Count: 1 } k && t.Property(k.Properties[0].Name).CurrentValue is { } v)
                tracked.Add((t.Metadata, v));
        var visible = new HashSet<(IEntityType, int)>();
        HashSet<int>? own = null;
        foreach (var e in entries)
        {
            if (e.State is EntityState.Unchanged or EntityState.Detached) continue;
            switch (e.Entity)
            {
                case Office o:
                    if (e.State != EntityState.Added && o.Id != office) throw Denied();
                    continue;
                case Company c:
                    if (e.State == EntityState.Added) c.OfficeId ??= office;
                    if (c.OfficeId != office || (e.State != EntityState.Added && OriginalOffice(e) != office)) throw Denied();
                    continue;
                case User u:
                    if (e.State == EntityState.Added) u.OfficeId ??= office;
                    if (u.OfficeId != office || (e.State != EntityState.Added && OriginalOffice(e) != office)) throw Denied();
                    continue;
                case AuditEntry audit:
                    if (e.State == EntityState.Added) audit.OfficeId ??= office;
                    if (audit.OfficeId != office || (e.State != EntityState.Added && OriginalOffice(e) != office))
                        throw Denied();
                    if (audit.CompanyId is int auditCompanyId && !Companies.Any(c => c.Id == auditCompanyId))
                        throw Denied();
                    if (e.State != EntityState.Added)
                    {
                        var auditId = (long)e.Property(nameof(AuditEntry.Id)).OriginalValue!;
                        // A detached entity can claim this office's id while actually referring to another office's row.
                        if (!AuditLog.Any(a => a.Id == auditId)) throw Denied();
                    }
                    continue;
            }
            if (e.State != EntityState.Deleted) CheckReferences(e, tracked, visible);
            // A changed or deleted row must itself be one the office can see, even when it was attached rather than loaded.
            if (e.State != EntityState.Added && e.Metadata.GetQueryFilter() != null && e.Metadata.FindPrimaryKey() is { Properties.Count: 1 } pk &&
                e.Property(pk.Properties[0].Name).OriginalValue is int rowId && !Visible(e.Metadata, pk.Properties[0].Name, rowId, visible))
                throw Denied();
            var prop = e.Metadata.FindProperty("CompanyId");
            if (prop == null || prop.ClrType != typeof(int)) continue;
            own ??= Companies.Select(c => c.Id).ToHashSet();
            var current = (int)e.Property("CompanyId").CurrentValue!;
            var original = (int)e.Property("CompanyId").OriginalValue!;
            // A company added in this same save has a temporary id, so it isn't in "own" yet.
            var ok = own.Contains(current) || tracked.Contains((Model.FindEntityType(typeof(Company))!, current)) && entries.Any(c => c.Entity is Company { Id: var id } && id == current && c.State == EntityState.Added);
            if (!ok || (e.State != EntityState.Added && !own.Contains(original))) throw Denied();
        }
    }

    /// <summary>
    /// Every row this one points to (account, contact, document, employee...) must be visible to the office.
    /// Stops ids picked from another office's data, e.g. a forged value in a drop-down.
    /// </summary>
    private void CheckReferences(EntityEntry e, HashSet<(IEntityType, object)> tracked, HashSet<(IEntityType, int)> visible)
    {
        foreach (var fk in e.Metadata.GetForeignKeys())
        {
            if (fk.Properties.Count != 1) continue;
            var principal = fk.PrincipalEntityType;
            if (principal.GetQueryFilter() == null) continue;
            if (e.Property(fk.Properties[0].Name).CurrentValue is not int id) continue;
            if (fk.Properties[0].Name == "CompanyId") continue; // checked against the office's companies
            if (tracked.Contains((principal, id))) continue;
            if (!Visible(principal, principal.FindPrimaryKey()!.Properties[0].Name, id, visible)) throw Denied();
        }
    }

    private bool Visible(IEntityType type, string key, int id, HashSet<(IEntityType, int)> cache)
    {
        if (cache.Contains((type, id))) return true;
        if (!(bool)VisibleMethod.MakeGenericMethod(type.ClrType).Invoke(this, [key, id])!) return false;
        cache.Add((type, id));
        return true;
    }

    private static readonly System.Reflection.MethodInfo VisibleMethod =
        typeof(AccAIDbContext).GetMethod(nameof(IsVisible), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

    private bool IsVisible<T>(string key, int id) where T : class => Set<T>().Any(x => EF.Property<int>(x, key) == id);

    private static int? OriginalOffice(EntityEntry e) => (int?)e.Property("OfficeId").OriginalValue;

    private static InvalidOperationException Denied() => new("Достъпът до данни на друг офис е забранен.");

    /// <summary>Saves without writing audit rows, for copying an existing audit trail. The office walls still apply.</summary>
    public Task<int> SaveChangesWithoutAuditAsync(CancellationToken ct = default)
    {
        GuardOffice();
        RegulatoryModel.Guard(this);
        return base.SaveChangesAsync(true, ct);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardOffice();
        RegulatoryModel.Guard(this);
        var audit = CollectAudit();
        var result = base.SaveChanges(acceptAllChangesOnSuccess);
        if (WriteAudit(audit)) base.SaveChanges(acceptAllChangesOnSuccess);
        return result;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        GuardOffice();
        RegulatoryModel.Guard(this);
        var audit = CollectAudit();
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        if (WriteAudit(audit)) await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        return result;
    }

    private List<(EntityEntry Entry, string Action, Dictionary<string, object?> Changes)> CollectAudit()
    {
        ChangeTracker.DetectChanges();
        var list = new List<(EntityEntry, string, Dictionary<string, object?>)>();
        foreach (var e in ChangeTracker.Entries())
        {
            if (e.Entity is AuditEntry || e.State is EntityState.Unchanged or EntityState.Detached) continue;
            // Regulatory rows have their own append-only, hash-chained journal.
            if (RegulatoryModel.IsRegulatory(e.Entity)) continue;
            var changes = e.Properties
                .Where(p => e.State != EntityState.Modified || p.IsModified)
                .Where(p => p.Metadata.Name is not (nameof(User.PasswordHash) or nameof(Office.AssistantKeyProtected)))
                .ToDictionary(p => p.Metadata.Name, p => e.State == EntityState.Deleted ? p.OriginalValue : p.CurrentValue);
            list.Add((e, e.State.ToString(), changes));
        }
        return list;
    }

    /// <summary>Adds audit rows after the save so new entities have their ids. Returns true if rows were added.</summary>
    private bool WriteAudit(List<(EntityEntry Entry, string Action, Dictionary<string, object?> Changes)> items)
    {
        if (items.Count == 0) return false;
        foreach (var (entry, action, changes) in items)
        {
            var id = entry.Properties.FirstOrDefault(p => p.Metadata.IsPrimaryKey())?.CurrentValue?.ToString() ?? "";
            if (changes.ContainsKey("Id")) changes["Id"] = id;
            AuditLog.Add(new AuditEntry
            {
                TimestampUtc = DateTime.UtcNow,
                UserName = _user.UserName,
                OfficeId = OfficeId ?? entry.Entity switch { Company c => c.OfficeId, User u => u.OfficeId, Office o => o.Id, _ => null },
                CompanyId = entry.Entity switch
                {
                    Company c => c.Id,
                    FiscalYear f => f.CompanyId,
                    Account a => a.CompanyId,
                    Contact c => c.CompanyId,
                    JournalEntry j => j.CompanyId,
                    Document d => d.CompanyId,
                    VatTurnoverAdjustment v => v.CompanyId,
                    Payment p => p.CompanyId,
                    Item i => i.CompanyId,
                    FixedAsset f => f.CompanyId,
                    DepreciationRun r => r.CompanyId,
                    TaxLossCarryForward l => l.CompanyId,
                    TaxLossApplication l => l.CompanyId,
                    TaxResearchDevelopmentExpense r => r.CompanyId,
                    TaxDifference d => d.CompanyId,
                    TaxDifferenceReversal r => r.CompanyId,
                    Warehouse w => w.CompanyId,
                    StockMovement m => m.CompanyId,
                    _ => null,
                },
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = id,
                Action = action,
                Changes = JsonSerializer.Serialize(changes),
            });
        }
        return true;
    }
}
