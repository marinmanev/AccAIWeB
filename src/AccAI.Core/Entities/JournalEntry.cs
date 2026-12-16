namespace AccAI.Core.Entities;

/// <summary>A balanced accounting entry (счетоводна статия) with two or more lines.</summary>
public class JournalEntry
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public int FiscalYearId { get; set; }
    /// <summary>Sequential number within the fiscal year.</summary>
    public int Number { get; set; }
    public DateOnly Date { get; set; }
    public string Description { get; set; } = "";
    /// <summary>The document this entry was generated from, if any.</summary>
    public int? DocumentId { get; set; }
    /// <summary>Set when this entry reverses (сторнира) another one.</summary>
    public int? ReversesEntryId { get; set; }
    public bool IsReversed { get; set; }
    /// <summary>Year-end closing entry (приключване). Statements leave it out so revenue and expense show their turnover.</summary>
    public bool IsClosing { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }

    public List<JournalLine> Lines { get; set; } = new();

    public decimal TotalDebit => Lines.Sum(l => l.Debit);
    public decimal TotalCredit => Lines.Sum(l => l.Credit);
}

public class JournalLine
{
    public int Id { get; set; }
    public int JournalEntryId { get; set; }
    public int AccountId { get; set; }
    public Account? Account { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public int? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public string? Note { get; set; }
}
