namespace AccAI.Core.Banking;

/// <summary>One movement read from a bank statement file.</summary>
public sealed record BankTransaction(
    string TransactionId,
    DateOnly BookingDate,
    decimal Amount,          // positive = money in, negative = money out
    string Currency,
    string? CounterpartyName,
    string? CounterpartyIban,
    string? Reference);

public sealed record BankStatement(string AccountIban, string Currency, DateOnly? From, DateOnly? To, IReadOnlyList<BankTransaction> Transactions);
