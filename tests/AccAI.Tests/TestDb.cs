using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Tests;

/// <summary>
/// An in-memory SQLite database with one VAT registered company, open for 2026.
/// With ACCAI_TEST_POSTGRES set to a connection string, each test gets its own new PostgreSQL database instead.
/// </summary>
public sealed class TestDb : IAsyncDisposable
{
    private readonly SqliteConnection? _conn;
    private readonly string? _pg;
    private readonly ICurrentUser? _user;
    public AccAIDbContext Db { get; }
    public Company Company { get; private set; } = null!;
    public LedgerService Ledger { get; }
    public DocumentService Documents { get; }
    public ContactService Contacts { get; }
    public AccountService Accounts { get; }

    /// <summary>МОД entered by hand for months without a verified table (equal to the 2026 minimum wage, a safe lower bound).</summary>
    public const decimal ManualMinimumInsurableIncome = 620.20m;
    public const string ManualMinimumInsurableIncomeSource = "Въведено ръчно за теста: приложение № 1 към ЗБДОО 2026, КИД 69.20, група 2";

    public static string? PostgresServer => Environment.GetEnvironmentVariable("ACCAI_TEST_POSTGRES");

    private TestDb(ICurrentUser? user = null)
    {
        _user = user;
        if (PostgresServer is string server)
        {
            _pg = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = "accai_test_" + Guid.NewGuid().ToString("N") }.ToString();
            Db = new AccAIDbContext(AccAI.Data.Postgres.PostgresDatabase.Options(_pg), _user);
        }
        else
        {
            _conn = new SqliteConnection("Data Source=:memory:");
            _conn.Open();
            Db = new AccAIDbContext(new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite(_conn).Options, _user);
        }
        AccAI.Data.Database.Migrate(Db);
        Ledger = new LedgerService(Db);
        Documents = new DocumentService(Db, Ledger);
        Contacts = new ContactService(Db);
        Accounts = new AccountService(Db);
    }

    /// <summary>An empty database, optionally scoped to an office, without the test company.</summary>
    public static TestDb CreateEmpty(ICurrentUser? user = null) => new(user);

    public static async Task<TestDb> CreateAsync(bool vatRegistered = true)
    {
        var t = new TestDb();
        t.Company = await new CompanyService(t.Db).CreateAsync(new Company
        {
            Name = "Тест ЕООД",
            Eik = "121684727",
            IsVatRegistered = vatRegistered,
            VatNumber = vatRegistered ? "BG121684727" : null,
        }, 2026);
        return t;
    }

    /// <summary>A second context on the same in-memory database, for code that opens its own.</summary>
    public AccAIDbContext NewContext() => NewContext(null);

    public AccAIDbContext NewContext(ICurrentUser? user) => new(
        _pg != null ? AccAI.Data.Postgres.PostgresDatabase.Options(_pg) : new DbContextOptionsBuilder<AccAIDbContext>().UseSqlite(_conn!).Options,
        user ?? _user);

    /// <summary>
    /// A temporary tax difference from 2025 partly reversed in 2026 and a permanent one, written straight to the
    /// tables so that transfer tests do not depend on the validation rules of the closing service.
    /// </summary>
    public static async Task<(TaxDifference Temporary, TaxDifferenceReversal Reversal)> AddTaxDifferencesAsync(AccAIDbContext db, int companyId)
    {
        var temporary = new TaxDifference
        {
            CompanyId = companyId, OriginYear = 2025, Description = "Неизплатени доходи на физически лица", Nature = TaxDifferenceNature.Temporary,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 1200m, ExpectedReversalYear = 2026,
            LegalBasis = "чл. 42, ал. 1 ЗКПО", EvidenceReference = "Ведомост 12/2025",
        };
        var permanent = new TaxDifference
        {
            CompanyId = companyId, OriginYear = 2026, Description = "Глоби", Nature = TaxDifferenceNature.Permanent,
            Direction = TaxDifferenceDirection.IncreaseTaxableResult, Amount = 300m,
            LegalBasis = "чл. 26, т. 2 ЗКПО", EvidenceReference = "НП 15/2026",
        };
        db.TaxDifferences.AddRange(temporary, permanent);
        await db.SaveChangesAsync();
        var reversal = new TaxDifferenceReversal
        {
            CompanyId = companyId, TaxDifferenceId = temporary.Id, Year = 2026, Amount = 700m,
            LegalBasis = "чл. 42, ал. 2 ЗКПО", EvidenceReference = "Банково извлечение 03/2026",
        };
        db.TaxDifferenceReversals.Add(reversal);
        await db.SaveChangesAsync();
        return (temporary, reversal);
    }

    public Task<Account> Acc(string code) => Accounts.GetByCodeAsync(Company.Id, code);

    public Task<Contact> AddContactAsync(string name = "Клиент АД", string eik = "831641791") =>
        Contacts.SaveAsync(new Contact { CompanyId = Company.Id, Name = name, Eik = eik, IsCustomer = true, IsSupplier = true });

    public async ValueTask DisposeAsync()
    {
        if (_pg != null) await Db.Database.EnsureDeletedAsync();
        await Db.DisposeAsync();
        if (_conn != null) await _conn.DisposeAsync();
    }
}
