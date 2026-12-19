namespace AccAI.Core.Closing;

/// <summary>Debit and credit totals of one posting account (and contact) for a period, closing entries left out.</summary>
public sealed record AccountTotals(string Code, int? ContactId, decimal Debit, decimal Credit)
{
    public decimal Balance => Debit - Credit;
}

public sealed record StatementLine(string Key, string Title, decimal Current, decimal Previous, int Level = 1, bool IsTotal = false);

/// <summary>
/// Abridged balance sheet and income statement (съкратен счетоводен баланс и отчет за приходите и разходите)
/// for small and micro enterprises, built from account totals. Accounts are mapped by their national chart code.
/// </summary>
public static class FinancialStatements
{
    /// <param name="balances">Totals from the start of the books to the end of each year.</param>
    public static List<StatementLine> BalanceSheet(IReadOnlyList<AccountTotals> current, IReadOnlyList<AccountTotals> previous)
    {
        var c = Balance.From(current);
        var p = Balance.From(previous);
        StatementLine L(string key, string title, Func<Balance, decimal> f, int level = 1, bool total = false) =>
            new(key, title, f(c), f(p), level, total);

        return new List<StatementLine>
        {
            L("A", "АКТИВ", _ => 0, 0, true),
            L("A.B", "Б. Нетекущи (дълготрайни) активи", b => b.Intangible + b.Tangible + b.LongFinancial, 1, true),
            L("A.B.I", "I. Нематериални активи", b => b.Intangible, 2),
            L("A.B.II", "II. Дълготрайни материални активи", b => b.Tangible, 2),
            L("A.B.III", "III. Дългосрочни финансови активи", b => b.LongFinancial, 2),
            L("A.C", "В. Текущи (краткотрайни) активи", b => b.Inventory + b.Receivables + b.Cash, 1, true),
            L("A.C.I", "I. Материални запаси", b => b.Inventory, 2),
            L("A.C.II", "II. Вземания", b => b.Receivables, 2),
            L("A.C.IV", "IV. Парични средства", b => b.Cash, 2),
            L("A.T", "СУМА НА АКТИВА", b => b.TotalAssets, 0, true),
            L("P", "ПАСИВ", _ => 0, 0, true),
            L("P.A", "А. Собствен капитал", b => b.Equity, 1, true),
            L("P.A.I", "I. Записан капитал", b => b.Capital, 2),
            L("P.A.IV", "IV. Резерви", b => b.Reserves, 2),
            L("P.A.V", "V. Натрупана печалба (загуба) от минали години", b => b.RetainedEarnings, 2),
            L("P.A.VI", "VI. Текуща печалба (загуба)", b => b.CurrentResult, 2),
            L("P.C", "В. Задължения", b => b.Liabilities, 1, true),
            L("P.C.1", "до 1 година", b => b.Liabilities - b.LongLiabilities, 2),
            L("P.C.2", "над 1 година", b => b.LongLiabilities, 2),
            L("P.T", "СУМА НА ПАСИВА", b => b.TotalEquityAndLiabilities, 0, true),
        };
    }

    /// <param name="current">Turnover of the year (closing entries left out).</param>
    public static List<StatementLine> IncomeStatement(IReadOnlyList<AccountTotals> current, IReadOnlyList<AccountTotals> previous)
    {
        var c = Income.From(current);
        var p = Income.From(previous);
        StatementLine L(string key, string title, Func<Income, decimal> f, int level = 1, bool total = false) =>
            new(key, title, f(c), f(p), level, total);
        return new List<StatementLine>
        {
            L("R", "ПРИХОДИ", b => b.TotalRevenue, 0, true),
            L("R.1", "Нетни приходи от продажби", b => b.Sales, 1),
            L("R.2", "Други приходи", b => b.OtherIncome, 1),
            L("R.3", "Финансови приходи", b => b.FinancialIncome, 1),
            L("E", "РАЗХОДИ", b => b.TotalExpenses, 0, true),
            L("E.1", "Балансова стойност на продадените активи", b => b.CostOfSales, 1),
            L("E.2", "Разходи за суровини, материали и външни услуги", b => b.Materials, 1),
            L("E.3", "Разходи за персонала", b => b.Staff, 1),
            L("E.4", "Разходи за амортизация и обезценка", b => b.Depreciation, 1),
            L("E.5", "Други разходи", b => b.OtherExpenses, 1),
            L("E.6", "Финансови разходи", b => b.FinancialExpenses, 1),
            L("PBT", "Печалба (загуба) преди облагане", b => b.ProfitBeforeTax, 0, true),
            L("TAX", "Разходи за данъци от печалбата", b => b.Tax, 1),
            L("NET", "Печалба (загуба) за годината", b => b.NetProfit, 0, true),
        };
    }

    private static bool Starts(string code, params string[] prefixes) => prefixes.Any(code.StartsWith);

    private sealed class Balance
    {
        public decimal Intangible, Tangible, LongFinancial, Inventory, Receivables, Cash;
        public decimal Capital, Reserves, RetainedEarnings, CurrentResult, Liabilities, LongLiabilities;
        public decimal TotalAssets => Intangible + Tangible + LongFinancial + Inventory + Receivables + Cash;
        public decimal Equity => Capital + Reserves + RetainedEarnings + CurrentResult;
        public decimal TotalEquityAndLiabilities => Equity + Liabilities;

        public static Balance From(IEnumerable<AccountTotals> totals)
        {
            var b = new Balance();
            foreach (var t in totals)
            {
                var code = t.Code;
                var bal = t.Balance; // debit positive
                if (bal == 0) continue;
                switch (code[0])
                {
                    case '1':
                        if (Starts(code, "10")) b.Capital -= bal;
                        else if (Starts(code, "11")) b.Reserves -= bal;
                        else if (Starts(code, "121", "122")) b.RetainedEarnings -= bal;
                        else if (Starts(code, "123")) b.CurrentResult -= bal;
                        else { b.Liabilities -= bal; if (Starts(code, "15")) b.LongLiabilities -= bal; }
                        break;
                    case '2':
                        // Amortisation 241 reduces tangible assets, 242 intangible ones.
                        if (Starts(code, "21", "242")) b.Intangible += bal;
                        else if (Starts(code, "22", "23")) b.LongFinancial += bal;
                        else b.Tangible += bal;
                        break;
                    case '3': b.Inventory += bal; break;
                    case '4':
                        // Settlement accounts: a debit balance is a receivable, a credit balance a liability.
                        if (bal > 0) b.Receivables += bal; else b.Liabilities -= bal;
                        break;
                    case '5':
                        if (bal > 0) b.Cash += bal; else b.Liabilities -= bal; // overdraft
                        break;
                    case '6':
                    case '7':
                        // Before the year is closed, the result still sits on the revenue and expense accounts.
                        b.CurrentResult -= bal;
                        break;
                }
            }
            return b;
        }
    }

    private sealed class Income
    {
        public decimal Sales, OtherIncome, FinancialIncome, CostOfSales, Materials, Staff, Depreciation, OtherExpenses, FinancialExpenses, Tax;
        public decimal TotalRevenue => Sales + OtherIncome + FinancialIncome;
        public decimal TotalExpenses => CostOfSales + Materials + Staff + Depreciation + OtherExpenses + FinancialExpenses;
        public decimal ProfitBeforeTax => TotalRevenue - TotalExpenses;
        public decimal NetProfit => ProfitBeforeTax - Tax;

        public static Income From(IEnumerable<AccountTotals> totals)
        {
            var r = new Income();
            foreach (var t in totals)
            {
                var c = t.Code;
                if (Starts(c, "701", "702", "703", "704"))
                {
                    // The cost of goods and products sold is debited to 701/702 (Дт 702 / Кт 304).
                    r.Sales += t.Credit;
                    r.CostOfSales += t.Debit;
                }
                else if (Starts(c, "72", "73", "74", "75", "76", "77")) r.FinancialIncome += t.Credit - t.Debit;
                else if (c[0] == '7') r.OtherIncome += t.Credit - t.Debit;
                else if (Starts(c, "601", "602")) r.Materials += t.Balance;
                else if (Starts(c, "604", "605")) r.Staff += t.Balance;
                else if (Starts(c, "603")) r.Depreciation += t.Balance;
                else if (Starts(c, "62", "63", "64", "65", "66")) r.FinancialExpenses += t.Balance;
                else if (Starts(c, "69")) r.Tax += t.Balance;
                else if (c[0] == '6') r.OtherExpenses += t.Balance;
            }
            return r;
        }
    }
}

/// <summary>Corporate income tax (ЗКПО): 10% of the accounting result adjusted for tax purposes.</summary>
public sealed record TaxComputation(
    decimal AccountingResult, decimal AccountingDepreciation, decimal TaxDepreciation,
    decimal OtherIncreases, decimal OtherDecreases, decimal LossesCarriedForward,
    TaxLossCarryForwardResult? LossCarryForward = null,
    decimal ResearchDevelopmentReduction = 0m,
    TaxDifferenceYearTotals? RegisteredTaxDifferences = null)
{
    public const decimal Rate = 10m;
    public decimal RegisteredDifferenceIncreases => RegisteredTaxDifferences?.Increases ?? 0m;
    public decimal RegisteredDifferenceDecreases => RegisteredTaxDifferences?.Decreases ?? 0m;
    public decimal TaxResult => AccountingResult + AccountingDepreciation - TaxDepreciation +
        OtherIncreases + RegisteredDifferenceIncreases - OtherDecreases - RegisteredDifferenceDecreases -
        ResearchDevelopmentReduction;
    /// <summary>Loss deductions use the statutory vintage schedule when one is supplied.</summary>
    public decimal TaxableProfit => LossCarryForward?.TaxableProfit ?? Math.Max(TaxResult - Math.Max(LossesCarriedForward, 0), 0);
    public decimal LossesApplied => LossCarryForward?.Deducted ?? Math.Max(LossesCarriedForward, 0);
    public decimal Tax => decimal.Round(TaxableProfit * Rate / 100m, 2, MidpointRounding.AwayFromZero);
}
