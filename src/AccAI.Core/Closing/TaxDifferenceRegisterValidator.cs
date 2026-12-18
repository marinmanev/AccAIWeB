using AccAI.Core.Entities;

namespace AccAI.Core.Closing;

/// <summary>
/// Structural rules of the tax difference register (чл. 2 и сл. ЗКПО – данъчен финансов резултат като
/// преобразуван счетоводен резултат). Used before saving, before closing a year and when a company file is
/// imported, so damaged or hand-edited data cannot reach the tax computation.
/// </summary>
public static class TaxDifferenceRegisterValidator
{
    /// <summary>Errors that make the register unusable for a tax computation. Empty when the register is consistent.</summary>
    public static List<string> StructuralErrors(IReadOnlyCollection<TaxDifference> differences, IReadOnlyCollection<TaxDifferenceReversal> reversals)
    {
        var errors = new List<string>();
        var byId = new Dictionary<int, TaxDifference>();
        foreach (var d in differences)
        {
            var label = $"Данъчна разлика №{d.Id} ({d.OriginYear} г.)";
            if (!byId.TryAdd(d.Id, d)) errors.Add($"{label}: повторен идентификатор.");
            if (d.OriginYear < 2000 || d.OriginYear > 2100) errors.Add($"{label}: невалидна година на възникване.");
            if (string.IsNullOrWhiteSpace(d.Description)) errors.Add($"{label}: липсва описание.");
            if (d.Amount <= 0m) errors.Add($"{label}: сумата трябва да е положителна.");
            if (decimal.Round(d.Amount, 2) != d.Amount) errors.Add($"{label}: сумата има повече от два знака след десетичната запетая.");
            if (!Enum.IsDefined(d.Nature)) errors.Add($"{label}: невалиден вид (постоянна/временна).");
            if (!Enum.IsDefined(d.Direction)) errors.Add($"{label}: невалидна посока (увеличение/намаление).");
            if (d.Nature == TaxDifferenceNature.Temporary && (d.ExpectedReversalYear is null || d.ExpectedReversalYear <= d.OriginYear))
                errors.Add($"{label}: временната разлика няма валидна година на обратно проявление.");
            if (d.Nature == TaxDifferenceNature.Permanent && d.ExpectedReversalYear is not null)
                errors.Add($"{label}: постоянната разлика не може да има година на обратно проявление.");
        }

        var seen = new HashSet<int>();
        foreach (var r in reversals)
        {
            var label = $"Обратно проявление №{r.Id} ({r.Year} г.)";
            if (!seen.Add(r.Id)) errors.Add($"{label}: повторен идентификатор.");
            if (r.Amount <= 0m) errors.Add($"{label}: сумата трябва да е положителна.");
            if (decimal.Round(r.Amount, 2) != r.Amount) errors.Add($"{label}: сумата има повече от два знака след десетичната запетая.");
            if (!byId.TryGetValue(r.TaxDifferenceId, out var origin))
            {
                errors.Add($"{label}: сочи към липсваща данъчна разлика №{r.TaxDifferenceId}.");
                continue;
            }
            if (origin.CompanyId != r.CompanyId) errors.Add($"{label}: принадлежи на друга фирма от разликата, която сторнира.");
            if (origin.Nature != TaxDifferenceNature.Temporary) errors.Add($"{label}: постоянна разлика не може да има обратно проявление.");
            if (r.Year <= origin.OriginYear) errors.Add($"{label}: годината трябва да е след годината на възникване ({origin.OriginYear}).");
        }

        foreach (var g in reversals.GroupBy(r => r.TaxDifferenceId))
        {
            if (!byId.TryGetValue(g.Key, out var origin)) continue;
            var total = g.Sum(r => r.Amount);
            if (total > origin.Amount)
                errors.Add($"Данъчна разлика №{origin.Id}: обратните проявления ({total:0.00}) надхвърлят първоначалната сума ({origin.Amount:0.00}).");
        }
        return errors;
    }

    /// <summary>
    /// Documentation gaps: every adjustment of the tax result must name its legal basis and the document that proves it.
    /// Records created before these fields were required are reported so they can be completed before closing.
    /// </summary>
    public static List<string> DocumentationErrors(IEnumerable<TaxDifference> differences, IEnumerable<TaxDifferenceReversal> reversals)
    {
        var errors = new List<string>();
        foreach (var d in differences)
        {
            if (string.IsNullOrWhiteSpace(d.LegalBasis)) errors.Add($"Данъчна разлика „{d.Description}“ ({d.OriginYear} г.): липсва правно основание.");
            if (string.IsNullOrWhiteSpace(d.EvidenceReference)) errors.Add($"Данъчна разлика „{d.Description}“ ({d.OriginYear} г.): липсва документ/доказателство.");
        }
        foreach (var r in reversals)
        {
            if (string.IsNullOrWhiteSpace(r.LegalBasis)) errors.Add($"Обратно проявление №{r.Id} ({r.Year} г.): липсва правно основание.");
            if (string.IsNullOrWhiteSpace(r.EvidenceReference)) errors.Add($"Обратно проявление №{r.Id} ({r.Year} г.): липсва документ/доказателство.");
        }
        return errors;
    }
}
