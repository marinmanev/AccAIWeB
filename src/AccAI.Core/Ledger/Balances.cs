namespace AccAI.Core.Ledger;

/// <summary>One row of a trial balance (оборотна ведомост).</summary>
public sealed record TrialBalanceRow(
    string Code,
    string Name,
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal TurnoverDebit,
    decimal TurnoverCredit,
    decimal ClosingDebit,
    decimal ClosingCredit)
{
    /// <summary>Nets a debit and credit total into a one sided balance.</summary>
    public static (decimal Debit, decimal Credit) Net(decimal debit, decimal credit) =>
        debit >= credit ? (debit - credit, 0m) : (0m, credit - debit);
}

/// <summary>One movement on an account card (аналитична карта на сметка).</summary>
public sealed record AccountCardRow(
    DateOnly Date,
    int EntryNumber,
    string Description,
    string? ContactName,
    decimal Debit,
    decimal Credit,
    decimal Balance);
