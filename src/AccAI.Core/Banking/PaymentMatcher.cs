using System.Text.RegularExpressions;

namespace AccAI.Core.Banking;

/// <summary>An invoice that is not fully paid yet.</summary>
public sealed record OpenItem(int DocumentId, string Number, DateOnly IssueDate, int ContactId, string ContactName,
    string? ContactIban, string? ContactEik, decimal Total, decimal Paid, DateOnly? DueDate = null)
{
    public decimal Open => Total - Paid;
}

public sealed record MatchSuggestion(OpenItem Item, decimal Amount, int Score, string Reason);

/// <summary>
/// Suggests which open invoices a bank movement pays. Rules, strongest first:
/// the invoice number appears in the payment reference; the IBAN or ЕИК of the counterparty matches; the amount matches exactly.
/// </summary>
public static partial class PaymentMatcher
{
    public const int AutoAcceptScore = 80;

    public static List<MatchSuggestion> Suggest(BankTransaction tx, IReadOnlyList<OpenItem> items)
    {
        var amount = Math.Abs(tx.Amount);
        var reference = tx.Reference ?? "";
        var numbersInText = Digits().Matches(reference).Select(m => m.Value.TrimStart('0')).ToHashSet();

        var scored = new List<(OpenItem Item, int Score, string Reason)>();
        foreach (var item in items.Where(i => i.Open > 0))
        {
            int score = 0;
            var reasons = new List<string>();
            if (numbersInText.Contains(item.Number.TrimStart('0'))) { score += 60; reasons.Add("номер на фактура в основанието"); }
            bool sameParty = false;
            if (!string.IsNullOrEmpty(tx.CounterpartyIban) && Same(tx.CounterpartyIban, item.ContactIban)) { score += 30; reasons.Add("IBAN"); sameParty = true; }
            else if (!string.IsNullOrEmpty(item.ContactEik) && reference.Contains(item.ContactEik)) { score += 25; reasons.Add("ЕИК"); sameParty = true; }
            else if (!string.IsNullOrEmpty(tx.CounterpartyName) && SimilarName(tx.CounterpartyName, item.ContactName)) { score += 20; reasons.Add("име"); sameParty = true; }
            if (item.Open == amount) { score += 25; reasons.Add("сума"); }
            if (score > 0 && (sameParty || score >= 60)) scored.Add((item, Math.Min(score, 100), string.Join(", ", reasons)));
        }

        // Allocate the amount to the best candidates, oldest first among equals.
        var result = new List<MatchSuggestion>();
        var left = amount;
        foreach (var (item, score, reason) in scored.OrderByDescending(s => s.Score).ThenBy(s => s.Item.IssueDate))
        {
            if (left <= 0) break;
            var take = Math.Min(left, item.Open);
            result.Add(new MatchSuggestion(item, take, score, reason));
            left -= take;
        }
        return result;
    }

    private static bool Same(string a, string? b) =>
        b != null && Normalize(a) == Normalize(b);

    private static string Normalize(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    /// <summary>Compares names without legal form words like ЕООД, ООД, АД, ЕТ.</summary>
    private static bool SimilarName(string a, string b)
    {
        static string Core(string s) => LegalForm().Replace(Normalize(s.Replace("\"", " ")), "");
        var x = Core(a);
        var y = Core(b);
        return x.Length >= 3 && y.Length >= 3 && (x.Contains(y) || y.Contains(x));
    }

    [GeneratedRegex(@"\d{4,10}")]
    private static partial Regex Digits();

    [GeneratedRegex("(ЕООД|ООД|ЕАД|АД|ЕТ|КД|СД|EOOD|OOD|EAD|AD|ET|LTD|GMBH)$")]
    private static partial Regex LegalForm();
}
