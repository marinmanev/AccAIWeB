using System.Security.Claims;
using AccAI.Core.Entities;
using AccAI.Data;
using AccAI.Data.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Web;

/// <summary>
/// One browser tab's state: the signed-in user, their office and the open company.
/// Every database context it creates is walled to the user's office.
/// </summary>
public sealed class AppSession(DbContextOptions<AccAIDbContext> options, AuthenticationStateProvider auth) : ICurrentUser
{
    // -1 until the user is loaded: a context must never run without an office, which would see every office.
    private int _officeId = -1;
    private bool _loaded;

    public User? User { get; private set; }
    public Office? Office { get; private set; }
    public Company? Company { get; private set; }
    public List<Company> Companies { get; private set; } = [];

    public string UserName => User?.UserName ?? "anonymous";
    public int? OfficeId => _officeId;
    public bool IsAdmin => User?.Role == UserRole.Admin;
    public bool CanEdit => User?.Role is UserRole.Admin or UserRole.Accountant;
    public int CompanyId => Company?.Id ?? throw new InvalidOperationException("Няма избрана фирма.");

    /// <summary>Raised when the open company or the company list changes.</summary>
    public event Action? Changed;

    /// <summary>Loads the user from the cookie. False when the cookie is missing, the user was disabled or the office was closed.</summary>
    public async Task<bool> EnsureLoadedAsync()
    {
        if (_loaded) return User != null;
        _loaded = true;
        var principal = (await auth.GetAuthenticationStateAsync()).User;
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            !int.TryParse(principal.FindFirstValue(AccountEndpoints.OfficeClaim), out var officeId)) return false;
        _officeId = officeId;
        await using var db = CreateDb();
        User = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.IsActive);
        Office = await db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == officeId && o.IsActive);
        if (User == null || Office == null) { User = null; _officeId = -1; return false; }
        await ReloadCompaniesAsync();
        return true;
    }

    public async Task ReloadCompaniesAsync(int? selectId = null)
    {
        Companies = await Run(s => s.Companies.ListAsync());
        Company = Companies.FirstOrDefault(c => c.Id == (selectId ?? Company?.Id)) ?? Companies.FirstOrDefault();
        Changed?.Invoke();
    }

    public void SelectCompany(int id)
    {
        Company = Companies.FirstOrDefault(c => c.Id == id) ?? Company;
        Changed?.Invoke();
    }

    public void RefreshUser(User user) => User = user;

    public AccAIDbContext CreateDb() => new(options, this);

    /// <summary>A short-lived context per operation, so one failed save can't leave half-tracked entities behind.</summary>
    public async Task<T> Run<T>(Func<Services, Task<T>> work)
    {
        await using var db = CreateDb();
        return await work(new Services(db));
    }

    public Task Run(Func<Services, Task> work) => Run<object?>(async s => { await work(s); return null; });

    public void RequireEdit()
    {
        if (!CanEdit) throw new ValidationFailedException(["Нямате права за промени."]);
    }

    public void RequireAdmin()
    {
        if (!IsAdmin) throw new ValidationFailedException(["Само администратор може да прави това."]);
    }
}

public sealed class Services(AccAIDbContext db)
{
    public AccAIDbContext Db { get; } = db;
    public CompanyService Companies { get; } = new(db);
    public UserService Users { get; } = new(db);
    public AccountService Accounts { get; } = new(db);
    public ContactService Contacts { get; } = new(db);
    public LedgerService Ledger => new(db);
    public DocumentService Documents => new(db, Ledger);
    public PaymentService Payments => new(db, Ledger);
    public InventoryService Inventory => new(db);
    public FixedAssetService Assets => new(db, Ledger);
    public ReportService Reports => new(db);
    public VatService Vat => new(db);
    public PayrollService Payroll => new(db, Ledger);
    public ClosingService Closing => new(db, Ledger);
}
