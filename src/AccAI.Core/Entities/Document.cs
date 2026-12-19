namespace AccAI.Core.Entities;

public enum DocumentDirection { Sale, Purchase }

public enum DocumentType
{
    Invoice,      // Фактура
    DebitNote,    // Дебитно известие
    CreditNote,   // Кредитно известие
    Protocol,     // Протокол (чл. 117 ЗДДС)
}

public enum PaymentMethod { BankTransfer, Cash, Card, Offset }

public enum DocumentStatus { Draft, Posted, Cancelled }

/// <summary>
/// Optional manual classification for the annual turnover under ЗДДС art. 168в.
/// Automatic uses the safe default from VatTreatment; ambiguous cases require review.
/// </summary>
public enum VatTurnoverOverride
{
    Automatic = 0,
    Include = 1,
    Exclude = 2,
    RequiresReview = 3,
}

/// <summary>
/// How a document is treated for VAT. It decides the column of the VAT ledgers (дневници по ЗДДС)
/// and, for reverse charge purchases, that AccAI self-assesses the VAT.
/// </summary>
public enum VatTreatment
{
    /// <summary>Domestic supply at the line rates. 0% lines of a sale are exempt supplies (кл. 19).</summary>
    Standard = 0,

    // Sales
    /// <summary>Износ и други доставки с 0% по глава трета (кл. 14).</summary>
    Export = 10,
    /// <summary>Вътреобщностна доставка на стоки, чл. 7 ЗДДС (кл. 15, VIES).</summary>
    IntraEuSupply = 11,
    /// <summary>Доставки по чл. 140, 146 и 173 ЗДДС (кл. 16).</summary>
    Article140 = 12,
    /// <summary>Услуги по чл. 21, ал. 2 с място на изпълнение в друга държава членка (кл. 17, VIES).</summary>
    EuServices = 13,
    /// <summary>Доставки по чл. 69, ал. 2 и дистанционни продажби (кл. 18).</summary>
    DistanceSales = 14,
    /// <summary>Освободени доставки (кл. 19).</summary>
    Exempt = 15,
    /// <summary>Доставка като посредник в тристранна операция (кл. 25, VIES).</summary>
    TriangularSupply = 16,

    // Purchases
    /// <summary>Без право на данъчен кредит (кл. 30). The VAT becomes part of the cost.</summary>
    NoCredit = 20,
    /// <summary>С право на частичен данъчен кредит (кл. 32/42).</summary>
    PartialCredit = 21,
    /// <summary>Вътреобщностно придобиване (ВОП). VAT is self-assessed with a protocol under чл. 117.</summary>
    IntraEuAcquisition = 22,
    /// <summary>Получена доставка по чл. 82, ал. 2-5 (обратно начисляване). VAT is self-assessed with a protocol.</summary>
    ReverseCharge = 23,
    /// <summary>Придобиване от посредник в тристранна операция (кл. 44).</summary>
    TriangularAcquisition = 24,
}

/// <summary>A sales or purchase document. Sales documents are numbered by AccAI; purchase documents keep the supplier's number.</summary>
public class Document
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public DocumentDirection Direction { get; set; }
    public DocumentType Type { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    /// <summary>Invoice number. In Bulgaria sales invoices use a 10 digit sequential number.</summary>
    public string Number { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    /// <summary>Дата на данъчното събитие.</summary>
    public DateOnly TaxEventDate { get; set; }
    public DateOnly? DueDate { get; set; }
    public int ContactId { get; set; }
    public Contact? Contact { get; set; }
    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.BankTransfer;
    public string Currency { get; set; } = "EUR";
    /// <summary>For debit and credit notes: the invoice they correct.</summary>
    public int? RelatedDocumentId { get; set; }
    /// <summary>Legal ground when VAT is 0% or not charged (e.g. "чл. 113, ал. 9 ЗДДС").</summary>
    public string? VatExemptionReason { get; set; }
    public string? Note { get; set; }
    public int? JournalEntryId { get; set; }
    /// <summary>Warehouse for lines with stocked items. Null uses the company's first warehouse.</summary>
    public int? WarehouseId { get; set; }
    public VatTreatment VatTreatment { get; set; } = VatTreatment.Standard;
    /// <summary>Manual annual VAT-turnover treatment under art. 168в. Automatic is the default.</summary>
    public VatTurnoverOverride VatTurnoverOverride { get; set; } = VatTurnoverOverride.Automatic;
    /// <summary>Required explanation when the accountant manually includes or excludes a document.</summary>
    public string? VatTurnoverNote { get; set; }
    /// <summary>Date the document was cancelled. A later VAT period gets an opposite-sign ledger row.</summary>
    public DateOnly? CancelledOn { get; set; }

    public List<DocumentLine> Lines { get; set; } = new();

    // Totals are stored so lists and VAT ledgers don't recompute; DocumentCalculator keeps them in sync.
    public decimal NetAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }

    /// <summary>Credit notes reduce revenue/expense and VAT, so their posted amounts are negative.</summary>
    public int Sign => Type == DocumentType.CreditNote ? -1 : 1;

    /// <summary>Reverse charge purchases: the supplier charges no VAT, the buyer self-assesses it (Dt 4531 / Ct 4532).</summary>
    public bool IsSelfAssessed => Direction == DocumentDirection.Purchase &&
        VatTreatment is VatTreatment.IntraEuAcquisition or VatTreatment.ReverseCharge;
}

/// <summary>Legal categories eligible for the reduced 9% VAT rate under ЗДДС art. 66a.</summary>
public enum ReducedVatCategory
{
    None = 0,
    Accommodation = 1,
    BooksAndPeriodicals = 2,
    BabyFood = 3,
    BabyDiapersAndHygiene = 4,
}

public class DocumentLine
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    /// <summary>Optional catalogue item. Stocked items move stock when the document is posted.</summary>
    public int? ItemId { get; set; }
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "бр.";
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    /// <summary>Discount in percent, 0 to 100.</summary>
    public decimal DiscountPercent { get; set; }
    /// <summary>VAT rate in percent: 20, 9 or 0.</summary>
    public decimal VatRate { get; set; } = 20;
    /// <summary>Required legal category when the line uses the reduced 9% rate.</summary>
    public ReducedVatCategory ReducedVatCategory { get; set; } = ReducedVatCategory.None;
    /// <summary>Revenue account for sales (e.g. 702, 703) or expense/asset account for purchases (e.g. 302, 602).</summary>
    public int AccountId { get; set; }
    public Account? Account { get; set; }

    public decimal NetAmount { get; set; }
}
