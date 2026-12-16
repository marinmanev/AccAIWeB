using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccAI.Core.Entities;
using AccAI.Core.Ledger;
using AccAI.Core.Vat;
using AccAI.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace AccAI.Data.Ai;

/// <summary>A tool the assistant may call: its name, what it does, and its input properties as JSON schema fragments.</summary>
public sealed record AssistantToolSpec(string Name, string Description, IReadOnlyDictionary<string, object> Properties, string[] Required);

/// <summary>A journal entry the assistant suggests. Nothing is posted until the user approves it.</summary>
public sealed record EntryProposal(DateOnly Date, string Description, string Reason, IReadOnlyList<ProposalLine> Lines)
{
    public decimal TotalDebit => Lines.Sum(l => l.Debit);
    public decimal TotalCredit => Lines.Sum(l => l.Credit);
}

public sealed record ProposalLine(int AccountId, string AccountCode, string AccountName, int? ContactId, string? ContactName,
    decimal Debit, decimal Credit, string? Note);

/// <summary>A tool input the assistant got wrong. The message goes back to it as an error result so it can retry.</summary>
public sealed class AssistantToolException(string message) : Exception(message);

/// <summary>
/// The tools the AI assistant can use over one company's books. Every tool only reads,
/// except propose_journal_entry, which checks an entry and hands it to the user for approval.
/// </summary>
public sealed class AssistantTools(Func<AccAIDbContext> createDb, int companyId)
{
    private const int MaxRows = 200;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Raised when the assistant proposes a valid entry. The UI shows it with Approve and Reject buttons.</summary>
    public event Action<EntryProposal>? ProposalMade;

    private static object Str(string description) => new { type = "string", description };
    private static object Date(string description) => new { type = "string", format = "date", description = description + " Format YYYY-MM-DD." };

    public static IReadOnlyList<AssistantToolSpec> Specs { get; } =
    [
        new("company_info",
            "Returns the company's name, EIK, VAT registration, currency, today's date and its fiscal years " +
            "(closed or open, locked-until date). Call this first when you need dates or the current year.",
            new Dictionary<string, object>(), []),
        new("list_accounts",
            "Lists the chart of accounts (Bulgarian National Chart of Accounts style codes). Use it to find the right " +
            "account code before proposing an entry. Group accounts (allow_posting=false) cannot be posted to; " +
            "requires_contact=true accounts need a contact on the line.",
            new Dictionary<string, object> { ["search"] = Str("Optional text or code prefix to filter by, e.g. '60' or 'наем'.") }, []),
        new("trial_balance",
            "Trial balance (оборотна ведомост) for a period: opening balance, turnover and closing balance per account. " +
            "Group accounts include their sub-accounts.",
            new Dictionary<string, object>
            {
                ["from"] = Date("First day of the period."),
                ["to"] = Date("Last day of the period."),
                ["code_prefix"] = Str("Optional account code prefix to limit the rows, e.g. '4' or '411'."),
            }, ["from", "to"]),
        new("account_card",
            "Movements on one account (аналитична карта) with a running balance, debit positive. The first row is the opening balance.",
            new Dictionary<string, object>
            {
                ["account_code"] = Str("Exact account code, e.g. '503'."),
                ["from"] = Date("First day of the period."),
                ["to"] = Date("Last day of the period."),
            }, ["account_code", "from", "to"]),
        new("open_items",
            "Unpaid invoices with how long they are overdue. Receivable = customers owe us, payable = we owe suppliers.",
            new Dictionary<string, object>
            {
                ["direction"] = new { type = "string", @enum = new[] { "receivable", "payable" } },
                ["as_of"] = Date("Optional date for the overdue days; defaults to today."),
            }, ["direction"]),
        new("find_contacts",
            "Searches customers and suppliers by name, EIK or VAT number.",
            new Dictionary<string, object> { ["text"] = Str("Part of the name, EIK or VAT number.") }, ["text"]),
        new("document_register",
            "Posted sales or purchase documents (invoices, credit and debit notes) of a period with their net, VAT and total.",
            new Dictionary<string, object>
            {
                ["direction"] = new { type = "string", @enum = new[] { "sales", "purchases" } },
                ["from"] = Date("First day of the period."),
                ["to"] = Date("Last day of the period."),
            }, ["direction", "from", "to"]),
        new("vat_return",
            "The VAT return (справка-декларация по ЗДДС) for a month, calculated from the VAT ledgers: the figures by cell " +
            "number (f01..f82), counts of ledger rows, and whether the month has been filed.",
            new Dictionary<string, object>
            {
                ["year"] = new { type = "integer" },
                ["month"] = new { type = "integer", minimum = 1, maximum = 12 },
            }, ["year", "month"]),
        new("financial_statements",
            "Balance sheet and income statement for a fiscal year (with the previous year for comparison), before year-end closing entries.",
            new Dictionary<string, object> { ["year"] = new { type = "integer" } }, ["year"]),
        new("propose_journal_entry",
            "Proposes a journal entry for the user to review. It is NOT posted: the user sees it with Approve and Reject " +
            "buttons. Use it when the user asks you to book something or to categorize an expense. The entry is checked " +
            "first (balanced, existing postable accounts, open period, contacts where required); if the check fails you " +
            "get the errors back and can fix them. Every line has either a debit or a credit amount, never both.",
            new Dictionary<string, object>
            {
                ["date"] = Date("Entry date."),
                ["description"] = Str("Entry description in Bulgarian, as it will appear in the journal."),
                ["reason"] = Str("One or two sentences for the user on why these accounts were chosen."),
                ["lines"] = new
                {
                    type = "array",
                    minItems = 2,
                    items = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["account_code"] = Str("Exact code of a postable account."),
                            ["debit"] = new { type = "number", minimum = 0 },
                            ["credit"] = new { type = "number", minimum = 0 },
                            ["contact"] = Str("EIK or exact name of the contact, for accounts that require one."),
                            ["note"] = Str("Optional line note."),
                        },
                        required = new[] { "account_code", "debit", "credit" },
                    },
                },
            }, ["date", "description", "reason", "lines"]),
    ];

    /// <summary>Runs a tool and returns its result as JSON text.</summary>
    public async Task<string> RunAsync(string name, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct = default)
    {
        await using var db = createDb();
        object result = name switch
        {
            "company_info" => await CompanyInfoAsync(db, ct),
            "list_accounts" => await ListAccountsAsync(db, OptString(input, "search"), ct),
            "trial_balance" => await TrialBalanceAsync(db, input),
            "account_card" => await AccountCardAsync(db, input, ct),
            "open_items" => await OpenItemsAsync(db, input),
            "find_contacts" => await FindContactsAsync(db, ReqString(input, "text")),
            "document_register" => await DocumentRegisterAsync(db, input),
            "vat_return" => await VatReturnAsync(db, input),
            "financial_statements" => await StatementsAsync(db, input),
            "propose_journal_entry" => await ProposeAsync(db, input, ct),
            _ => throw new AssistantToolException($"Unknown tool '{name}'."),
        };
        return JsonSerializer.Serialize(result, Json);
    }

    private async Task<object> CompanyInfoAsync(AccAIDbContext db, CancellationToken ct)
    {
        var c = await db.Companies.Include(x => x.FiscalYears).SingleAsync(x => x.Id == companyId, ct);
        return new
        {
            c.Name, c.Eik, c.IsVatRegistered, c.VatNumber, c.City, Currency = c.BaseCurrency,
            Today = DateOnly.FromDateTime(DateTime.Today),
            FiscalYears = c.FiscalYears.OrderBy(f => f.Year)
                .Select(f => new { f.Year, f.StartDate, f.EndDate, f.IsClosed, f.LockedUntil }),
        };
    }

    private async Task<object> ListAccountsAsync(AccAIDbContext db, string? search, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && a.IsActive).ToListAsync(ct);
        var rows = accounts
            .Where(a => string.IsNullOrWhiteSpace(search) || a.Code.StartsWith(search.Trim(), StringComparison.Ordinal) ||
                        a.Name.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .Select(a => new { a.Code, a.Name, Type = a.Type.ToString(), a.AllowPosting, a.RequiresContact })
            .ToList();
        return Limit(rows);
    }

    private async Task<object> TrialBalanceAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input)
    {
        var (from, to) = (ReqDate(input, "from"), ReqDate(input, "to"));
        CheckRange(from, to);
        var prefix = OptString(input, "code_prefix")?.Trim();
        var rows = (await new LedgerService(db).TrialBalanceAsync(companyId, from, to))
            .Where(r => string.IsNullOrEmpty(prefix) || r.Code.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
        return Limit(rows);
    }

    private async Task<object> AccountCardAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        var code = ReqString(input, "account_code").Trim();
        var (from, to) = (ReqDate(input, "from"), ReqDate(input, "to"));
        CheckRange(from, to);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.CompanyId == companyId && a.Code == code, ct)
            ?? throw new AssistantToolException($"No account with code '{code}'. Use list_accounts to find it.");
        var rows = await new LedgerService(db).AccountCardAsync(account.Id, from, to);
        return new { Account = account.ToString(), Rows = Limit(rows) };
    }

    private async Task<object> OpenItemsAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input)
    {
        var direction = ReqString(input, "direction") switch
        {
            "receivable" => PaymentDirection.Receipt,
            "payable" => PaymentDirection.Disbursement,
            var d => throw new AssistantToolException($"direction must be 'receivable' or 'payable', not '{d}'."),
        };
        var asOf = OptDate(input, "as_of") ?? DateOnly.FromDateTime(DateTime.Today);
        var rows = await new ReportService(db).AgingAsync(companyId, direction, asOf);
        return new { AsOf = asOf, Total = rows.Sum(r => r.Total), Items = Limit(rows) };
    }

    private async Task<object> FindContactsAsync(AccAIDbContext db, string text)
    {
        var rows = (await new ContactService(db).SearchAsync(companyId, text))
            .Select(c => new { c.Name, c.Eik, c.VatNumber, c.Country, c.City, c.IsCustomer, c.IsSupplier })
            .ToList();
        return Limit(rows);
    }

    private async Task<object> DocumentRegisterAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input)
    {
        var direction = ReqString(input, "direction") switch
        {
            "sales" => DocumentDirection.Sale,
            "purchases" => DocumentDirection.Purchase,
            var d => throw new AssistantToolException($"direction must be 'sales' or 'purchases', not '{d}'."),
        };
        var (from, to) = (ReqDate(input, "from"), ReqDate(input, "to"));
        CheckRange(from, to);
        var rows = await new ReportService(db).DocumentRegisterAsync(companyId, direction, from, to);
        return new { Net = rows.Sum(r => r.Net), Vat = rows.Sum(r => r.Vat), Total = rows.Sum(r => r.Total), Documents = Limit(rows) };
    }

    private async Task<object> VatReturnAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input)
    {
        var (year, month) = (ReqInt(input, "year"), ReqInt(input, "month"));
        if (month is < 1 or > 12) throw new AssistantToolException("month must be 1 to 12.");
        var data = await new VatService(db).PrepareAsync(companyId, new VatPeriod(year, month));
        return new
        {
            Period = $"{month:00}.{year}",
            Filed = data.Filed != null,
            SalesRows = data.Sales.Count,
            PurchaseRows = data.Purchases.Count,
            ViesRows = data.Vies.Count,
            Figures = data.Figures,
        };
    }

    private async Task<object> StatementsAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input)
    {
        var year = ReqInt(input, "year");
        var (balance, income) = await new ClosingService(db, new LedgerService(db)).StatementsAsync(companyId, year);
        return new { Year = year, BalanceSheet = balance, IncomeStatement = income };
    }

    private async Task<object> ProposeAsync(AccAIDbContext db, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        var date = ReqDate(input, "date");
        var description = ReqString(input, "description").Trim();
        var reason = OptString(input, "reason")?.Trim() ?? "";
        if (description.Length == 0) throw new AssistantToolException("description must not be empty.");
        if (!input.TryGetValue("lines", out var linesJson) || linesJson.ValueKind != JsonValueKind.Array)
            throw new AssistantToolException("lines must be an array.");

        var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId).ToListAsync(ct);
        var byCode = accounts.ToDictionary(a => a.Code, StringComparer.Ordinal);
        var contacts = await db.Contacts.AsNoTracking().Where(c => c.CompanyId == companyId).ToListAsync(ct);

        var errors = new List<string>();
        var lines = new List<ProposalLine>();
        int n = 0;
        foreach (var item in linesJson.EnumerateArray())
        {
            n++;
            if (item.ValueKind != JsonValueKind.Object) { errors.Add($"Line {n}: must be an object."); continue; }
            var fields = item.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            string code;
            decimal debit, credit;
            try
            {
                code = ReqString(fields, "account_code").Trim();
                debit = OptDecimal(fields, "debit") ?? 0;
                credit = OptDecimal(fields, "credit") ?? 0;
            }
            catch (AssistantToolException e) { errors.Add($"Line {n}: {e.Message}"); continue; }

            if (!byCode.TryGetValue(code, out var account)) { errors.Add($"Line {n}: no account with code '{code}'."); continue; }

            Contact? contact = null;
            var contactText = OptString(fields, "contact")?.Trim();
            if (!string.IsNullOrEmpty(contactText))
            {
                var matches = contacts.Where(c => c.Eik == contactText || c.VatNumber == contactText ||
                                                  string.Equals(c.Name, contactText, StringComparison.CurrentCultureIgnoreCase)).ToList();
                if (matches.Count == 1) contact = matches[0];
                else errors.Add(matches.Count == 0
                    ? $"Line {n}: no contact '{contactText}'. Use find_contacts, or ask the user to add the contact first."
                    : $"Line {n}: '{contactText}' matches several contacts; use the EIK.");
            }
            lines.Add(new ProposalLine(account.Id, account.Code, account.Name, contact?.Id, contact?.Name, debit, credit, OptString(fields, "note")));
        }
        if (n < 2) errors.Add("An entry needs at least two lines.");

        if (errors.Count == 0)
        {
            var year = await db.FiscalYears.AsNoTracking()
                .FirstOrDefaultAsync(f => f.CompanyId == companyId && f.StartDate <= date && f.EndDate >= date, ct);
            if (year == null) errors.Add($"There is no open fiscal year for {date:yyyy-MM-dd}.");
            else errors.AddRange(EntryValidator.Validate(ToEntry(companyId, date, description, lines), accounts.ToDictionary(a => a.Id), year));
        }
        if (errors.Count > 0)
            throw new AssistantToolException("The entry was not proposed:\n" + string.Join("\n", errors));

        var proposal = new EntryProposal(date, description, reason, lines);
        ProposalMade?.Invoke(proposal);
        return new
        {
            Status = "shown_to_user_for_approval",
            Note = "Not posted. The user will approve or reject it in the app; do not say it was booked.",
            TotalDebit = proposal.TotalDebit,
        };
    }

    /// <summary>Posts a proposal the user approved, through the normal ledger checks.</summary>
    public static Task<JournalEntry> PostAsync(LedgerService ledger, int companyId, EntryProposal p) =>
        ledger.PostAsync(ToEntry(companyId, p.Date, p.Description, p.Lines));

    private static JournalEntry ToEntry(int companyId, DateOnly date, string description, IEnumerable<ProposalLine> lines) => new()
    {
        CompanyId = companyId,
        Date = date,
        Description = description,
        Lines = lines.Select(l => new JournalLine
        {
            AccountId = l.AccountId, ContactId = l.ContactId, Debit = l.Debit, Credit = l.Credit, Note = l.Note,
        }).ToList(),
    };

    private static object Limit<T>(List<T> rows) => rows.Count <= MaxRows
        ? rows
        : new { Rows = rows.Take(MaxRows), Truncated = true, TotalRows = rows.Count, Hint = "Narrow the filter or period to see the rest." };

    private static void CheckRange(DateOnly from, DateOnly to)
    {
        if (to < from) throw new AssistantToolException("'to' is before 'from'.");
    }

    // Input readers. Inputs come from the model, so each one is checked and a clear error goes back on a mismatch.
    private static string? OptString(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        input.TryGetValue(key, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : throw new AssistantToolException($"'{key}' must be a string.")
            : null;

    private static string ReqString(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        OptString(input, key) ?? throw new AssistantToolException($"'{key}' is required.");

    private static int ReqInt(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : throw new AssistantToolException($"'{key}' must be a whole number.");

    private static decimal? OptDecimal(IReadOnlyDictionary<string, JsonElement> input, string key)
    {
        if (!input.TryGetValue(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out d)) return d;
        throw new AssistantToolException($"'{key}' must be a number.");
    }

    private static DateOnly? OptDate(IReadOnlyDictionary<string, JsonElement> input, string key)
    {
        var s = OptString(input, key);
        if (s == null) return null;
        return DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new AssistantToolException($"'{key}' must be a date as YYYY-MM-DD.");
    }

    private static DateOnly ReqDate(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        OptDate(input, key) ?? throw new AssistantToolException($"'{key}' is required.");
}
