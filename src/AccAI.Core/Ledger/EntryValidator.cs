using AccAI.Core.Entities;

namespace AccAI.Core.Ledger;

public sealed class LedgerException(string message) : Exception(message);

public static class EntryValidator
{
    /// <summary>Returns the problems with an entry, or an empty list when it can be posted.</summary>
    public static IReadOnlyList<string> Validate(JournalEntry entry, IReadOnlyDictionary<int, Account> accounts, FiscalYear year, bool ignoreLock = false)
    {
        var errors = new List<string>();

        if (year.IsClosed) errors.Add($"Финансовата {year.Year} година е приключена.");
        if (!year.Contains(entry.Date)) errors.Add($"Датата {entry.Date:dd.MM.yyyy} е извън финансовата {year.Year} година.");
        if (!ignoreLock && year.LockedUntil is { } locked && entry.Date <= locked)
            errors.Add($"Периодът до {locked:dd.MM.yyyy} е заключен.");
        if (entry.Lines.Count < 2) errors.Add("Статията трябва да има поне два реда.");

        for (int i = 0; i < entry.Lines.Count; i++)
        {
            var line = entry.Lines[i];
            var n = i + 1;
            if (line.Debit < 0 || line.Credit < 0) errors.Add($"Ред {n}: сумите не могат да са отрицателни. Използвайте сторно.");
            if (line.Debit != 0 && line.Credit != 0) errors.Add($"Ред {n}: редът трябва да е или дебит, или кредит.");
            if (line.Debit == 0 && line.Credit == 0) errors.Add($"Ред {n}: липсва сума.");
            if (decimal.Round(line.Debit, 2) != line.Debit || decimal.Round(line.Credit, 2) != line.Credit)
                errors.Add($"Ред {n}: сумите са с повече от два знака след десетичната запетая.");

            if (!accounts.TryGetValue(line.AccountId, out var account))
            {
                errors.Add($"Ред {n}: несъществуваща сметка.");
                continue;
            }
            if (account.CompanyId != entry.CompanyId) errors.Add($"Ред {n}: сметка {account.Code} е на друга фирма.");
            if (!account.AllowPosting) errors.Add($"Ред {n}: сметка {account.Code} е групова и не приема записвания.");
            if (!account.IsActive) errors.Add($"Ред {n}: сметка {account.Code} е неактивна.");
            if (account.RequiresContact && line.ContactId is null) errors.Add($"Ред {n}: сметка {account.Code} изисква контрагент.");
        }

        if (entry.TotalDebit != entry.TotalCredit)
            errors.Add($"Статията не е балансирана: дебит {entry.TotalDebit:N2}, кредит {entry.TotalCredit:N2}.");

        return errors;
    }
}
