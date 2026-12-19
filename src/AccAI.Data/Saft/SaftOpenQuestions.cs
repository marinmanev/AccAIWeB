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

    private const string Xsd = "BG_SAFT_Schema_V_1.0.3.xsd (вградено копие, SHA-256 " + NapSchemaStore.BuiltInSha256 + ")";

    public static readonly RegulatoryQuestion Ownership = new(
        "SAFT_OWNERSHIP",
        "SAF-T: IsPartOfGroup, UltimateOwner и действителни собственици",
        RegulatoryQuestionStatus.NeedsNRAClarification,
        "В XSD 1.0.3 елементът Header/Ownership е задължителен. IsPartOfGroup е задължителен и допуска само стойностите 1, 2, 3, 4 и 5 " +
        "(xs:enumeration). Петте елемента UltimateOwnerNameCyrillicBG, UltimateOwnerUICBG, UltimateOwnerNameCyrillicForeign, " +
        "UltimateOwnerNameLatinForeign и CountryForeign също са задължителни (minOccurs по подразбиране 1). Елементите BeneficialOwner* " +
        "са незадължителни (minOccurs=0). Значението на всеки код и кога се попълват UltimateOwner и BeneficialOwner са описани в " +
        "Приложение № 2 (SAF-T_BG_Structure_Definition 1.0.3). Приложението не можа да бъде изтеглено от nra.bg в тази среда.",
        "AccAI не предлага стойност по подразбиране и не показва значения на кодовете. Файлът не се създава, докато счетоводителят " +
        "не въведе кода и данните за собственост сам, по Приложение № 2. Фирмата никога не се записва като собственик на собствената си група. " +
        "BeneficialOwner* не се попълват.",
        Xsd + "; Приложение № 2 – непрочетено",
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
