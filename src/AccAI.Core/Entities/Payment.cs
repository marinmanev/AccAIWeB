namespace AccAI.Core.Entities;

public enum PaymentDirection
{
    /// <summary>Money comes in (приходен касов ордер, credit on the bank statement).</summary>
    Receipt,
    /// <summary>Money goes out (разходен касов ордер, debit on the bank statement).</summary>
    Disbursement,
}

public enum PaymentStatus { Draft, Posted, Cancelled }

/// <summary>A cash or bank movement. Posting it moves money between a cash/bank account and a counter account.</summary>
public class Payment
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public PaymentDirection Direction { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Draft;
    public DateOnly Date { get; set; }
    /// <summary>Order number for cash (sequential per year and direction) or the bank's reference.</summary>
    public string Number { get; set; } = "";
    /// <summary>The cash or bank account (501, 502, 503, 504 or their sub-accounts).</summary>
    public int MoneyAccountId { get; set; }
    public Account? MoneyAccount { get; set; }
    /// <summary>The other side: usually 411 for customer receipts and 401 for supplier payments.</summary>
    public int CounterAccountId { get; set; }
    public Account? CounterAccount { get; set; }
    public int? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Set when the payment came from an imported bank statement, to avoid importing it twice.</summary>
    public string? BankTransactionId { get; set; }
    public string? CounterpartyIban { get; set; }
    public int? JournalEntryId { get; set; }

    public List<PaymentAllocation> Allocations { get; set; } = new();
}

/// <summary>How much of a payment settles a given invoice. One payment can pay several invoices and vice versa.</summary>
public class PaymentAllocation
{
    public int Id { get; set; }
    public int PaymentId { get; set; }
    public int DocumentId { get; set; }
    public Document? Document { get; set; }
    public decimal Amount { get; set; }
}
