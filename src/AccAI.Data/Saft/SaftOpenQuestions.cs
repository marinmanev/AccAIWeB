using AccAI.Core;

namespace AccAI.Data.Saft;

/// <summary>What a month holds for the SAF-T monthly file.</summary>
public enum SaftMonthActivity
{
    /// <summary>At least one journal entry in the month.</summary>
    HasTransactions,
    /// <summary>No journal entry in the month, but accounts carry an opening or closing balance.</summary>
    NoTransactionsWithBalances,
    /// <summary>No journal entry and no balance in the month; the company has entries in other months of the year.</summary>
    NoTransactionsNoBalances,
    /// <summary>No journal entry in the whole fiscal year and no balances: no activity for the whole period.</summary>
    NoActivityWholePeriod,
}

public enum SaftFileStatus
{
    /// <summary>Valid against the schema; may be downloaded (it is still not submitted).</summary>
    Valid,
    /// <summary>Invalid because of data that the user can correct.</summary>
    Invalid,
    /// <summary>The schema cannot be met without inventing records and there is no official NAP instruction.</summary>
    NeedsNRAClarification,
}

/// <summary>SAF-T questions that the official schema leaves open and that AccAI will not settle by assumption.</summary>
public static class SaftOpenQuestions
{
    private static readonly DateOnly Checked = new(2026, 12, 19);

    private const string Xsd = "BG_SAFT_Schema_V_1.0.3.xsd (вграденото копие съвпада с официалния файл, SHA-256 " + NapSchemaStore.BuiltInSha256 + ")";

    public static readonly RegulatoryQuestion Ownership = new(
        "SAFT_OWNERSHIP",
        "SAF-T: UltimateOwnerNameCyrillicBG (S.O.7) при IsPartOfGroup 1, 2 или 5",
        RegulatoryQuestionStatus.NeedsNRAClarification,
        "Приложение № 2 (SAF-T_BG_Structure_Definition_V_1.0.3.xlsx, лист „5. Structures“, S.O.1–S.O.11) определя кодовете 1–5 и правилото: " +
        "при код 3 или 4 S.O.8–S.O.11 са задължителни, като при едно крайно предприятие майка се попълва българската или чуждестранната " +
        "част, а другата получава „00“; при код 1, 2 или 5 в S.O.8–S.O.11 се подава „00“. Тези правила са внедрени (SaftOwnershipRules). " +
        "Неясно остава само S.O.7 UltimateOwnerNameCyrillicBG при код 1, 2 или 5: XSD го изисква, а бележката дава „00“ само за S.O.8–S.O.11. " +
        "Официалните примерни файлове ползват код 1 с попълнени данни за предприятие майка, което противоречи на бележката. " +
        "BeneficialOwner* (S.O.2–S.O.6) са Optional; действителният собственик се определя по ЗМИП.",
        "При код 1, 2 или 5 AccAI изисква счетоводителят сам да въведе S.O.7 и не попълва стойност. S.O.8–S.O.11 получават „00“. " +
        "При код 3 или 4 фирмата не може да е собственото си предприятие майка. BeneficialOwner* не се подават (AccAI не събира тези данни).",
        "Приложение № 2 v1.0.3, SHA-256 e5ca32b5757c3b609694f53e32d541e1fc634404161ed1c9c9e6e18d0fc3a2a8, " +
        "https://nra.web.egov.bg/bg/documents/5270, изтеглено на 19.12.2026; " + Xsd,
        Checked);

    public static readonly RegulatoryQuestion EmptyMonth = new(
        "SAFT_EMPTY_MONTH",
        "SAF-T: месец без счетоводни движения",
        RegulatoryQuestionStatus.NeedsNRAClarification,
        "В XSD 1.0.3 GeneralLedgerEntries е задължителен и съдържа поне един Journal с поне един Transaction (minOccurs=1). " +
        "Customers и Suppliers изискват поне по един Customer/Supplier, SalesInvoices и PurchaseInvoices поне по един Invoice, " +
        "Payments поне един Payment. NumberOfEntries е xs:nonNegativeInteger (допуска 0), но без Transaction файлът не е валиден. " +
        "Началните и крайните салда се подават в MasterFilesMonthly/GeneralLedgerAccounts/Account (Opening*/Closing*Balance) " +
        "и не зависят от наличието на транзакции. Същото важи и за месец с движения, в който няма плащане, покупка или продажба: празната секция прави файла невалиден. " +
        "Официално указание на НАП за празен месец или празна секция не е намерено.",
        "AccAI не създава фиктивни операции, транзакции или нулеви документи. Файлът се проверява спрямо схемата; " +
        "ако единствените грешки са празни задължителни секции, статусът е NeedsNRAClarification и файлът не се изтегля. Липсата на дейност не се приема за освобождаване " +
        "от задължението за подаване.",
        Xsd + "; официално указание на НАП – не е намерено",
        Checked);

    public static IReadOnlyList<RegulatoryQuestion> All => [Ownership, EmptyMonth];

    /// <summary>Sections that the schema requires to hold at least one entry, and that are empty when nothing happened.</summary>
    public static readonly IReadOnlySet<string> ListSections = new HashSet<string>
    {
        "GeneralLedgerEntries", "Journal", "Customers", "Suppliers", "TaxTable", "UOMTable", "Products",
        "SalesInvoices", "PurchaseInvoices", "Payments",
    };

    private static readonly System.Text.RegularExpressions.Regex Incomplete =
        new(@"The element '(?<name>\w+)' in namespace '[^']*' has incomplete content", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The schema errors that only say a list section has no entry (e.g. no payment in the month).</summary>
    public static List<string> EmptySectionErrors(IEnumerable<string> schemaErrors) =>
        schemaErrors.Where(e => Incomplete.Match(e) is { Success: true } m && ListSections.Contains(m.Groups["name"].Value)).ToList();

    /// <summary>
    /// Status of a generated monthly file. Errors that only say that a list section is empty (no transactions,
    /// no payments, no purchases in the month) cannot be fixed by the user without inventing records, so they need
    /// NAP's instruction. Any other schema error is a data problem the user must fix first.
    /// </summary>
    public static SaftFileStatus Assess(SaftMonthActivity activity, IReadOnlyCollection<string> schemaErrors)
    {
        if (schemaErrors.Count == 0) return SaftFileStatus.Valid;
        return EmptySectionErrors(schemaErrors).Count == schemaErrors.Count
            ? SaftFileStatus.NeedsNRAClarification
            : SaftFileStatus.Invalid;
    }
}
