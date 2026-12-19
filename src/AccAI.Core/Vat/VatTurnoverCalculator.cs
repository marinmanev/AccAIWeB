using AccAI.Core.Entities;

namespace AccAI.Core.Vat;

public enum VatTurnoverDecision
{
    Include,
    Exclude,
    RequiresReview,
}

public sealed record VatTurnoverEvent(
    DateOnly Date,
    decimal Amount,
    VatTurnoverDecision Decision,
    string Description,
    string SourceReference,
    int? DocumentId,
    int? AdjustmentId,
    string Reason,
    string? EvidenceReference);

public sealed record VatTurnoverOverview(
    int Year,
    decimal NationalThreshold,
    decimal IncludedTurnover,
    decimal TurnoverLowerBound,
    decimal TurnoverUpperBound,
    decimal AmountRequiringReview,
    int ItemsRequiringReview,
    DateOnly? ConfirmedExceedDate,
    DateOnly? PotentialExceedDate,
    DateOnly? RegistrationEffectiveDate,
    DateOnly? ApplicationDeadline,
    IReadOnlyList<VatTurnoverEvent> Events)
{
    public bool ConfirmedThresholdExceeded => ConfirmedExceedDate is not null;
    public bool PossibleThresholdExceeded => PotentialExceedDate is not null;
    public decimal RemainingToThreshold => Math.Max(NationalThreshold - IncludedTurnover, 0m);
    public decimal ConfirmedExcess => Math.Max(IncludedTurnover - NationalThreshold, 0m);

    /// <summary>Legal basis of the threshold used for this year.</summary>
    public NormativeRule ThresholdRule => VatRegistrationRules.NationalThreshold(Year);

    /// <summary>
    /// Previous calendar year, when a threshold is configured for it. The national threshold is
    /// checked for the current and the previous calendar year (art. 96 / art. 168d ZDDS from 2026).
    /// Null when the previous year is outside the configured range (for 2026: 2025 used the old
    /// 12-month rule, which this calculator does not model).
    /// </summary>
    public VatTurnoverOverview? PreviousYear { get; init; }

    public bool PreviousYearThresholdExceeded => PreviousYear?.ConfirmedThresholdExceeded == true;
}

/// <summary>
/// Advisory calculation of the Bulgarian national annual VAT turnover under ЗДДС art. 168в.
/// Ambiguous categories are not silently included or excluded; they are shown as requiring review.
/// This calculator does not change the company's VAT registration status.
/// </summary>
public static class VatTurnoverCalculator
{
    /// <summary>
    /// National annual turnover threshold for the year. The amount, article and source are kept in
    /// <see cref="VatRegistrationRules.NationalThreshold"/>. Years outside 2026–2029 throw.
    /// </summary>
    public static decimal ThresholdForYear(int year) => VatRegistrationRules.NationalThreshold(year).Amount!.Value;

    public static (VatTurnoverDecision Decision, string Reason) Classify(Document document)
    {
        if (document.Direction != DocumentDirection.Sale)
            return (VatTurnoverDecision.Exclude, "Покупките не формират оборот на доставчика.");

        switch (document.VatTurnoverOverride)
        {
            case VatTurnoverOverride.Include:
                return (VatTurnoverDecision.Include, document.VatTurnoverNote ?? "Ръчно включване от счетоводител.");
            case VatTurnoverOverride.Exclude:
                return (VatTurnoverDecision.Exclude, document.VatTurnoverNote ?? "Ръчно изключване от счетоводител.");
            case VatTurnoverOverride.RequiresReview:
                return (VatTurnoverDecision.RequiresReview, document.VatTurnoverNote ?? "Изисква се счетоводна проверка.");
            case VatTurnoverOverride.Automatic:
                break;
            default:
                return (VatTurnoverDecision.RequiresReview, "Невалидна ръчна класификация.");
        }

        return document.VatTreatment switch
        {
            VatTreatment.Standard when document.Lines.Count > 0 && document.Lines.All(l => l.VatRate > 0m)
                => (VatTurnoverDecision.Include, "Облагаема вътрешна доставка по общия ред."),
            VatTreatment.Standard
                => (VatTurnoverDecision.RequiresReview, "Стандартен документ с 0% ставка: проверете основанието и правото на данъчен кредит."),
            VatTreatment.Export
                => (VatTurnoverDecision.Include, "Износ/доставка по глава трета – проверете мястото на изпълнение и правото на данъчен кредит."),
            VatTreatment.IntraEuSupply
                => (VatTurnoverDecision.Include, "Вътреобщностна доставка на стоки – включва се по чл. 168в, ал. 1."),
            VatTreatment.EuServices
                => (VatTurnoverDecision.Exclude, "Услуга по чл. 21, ал. 2 с място на изпълнение в друга държава членка."),
            VatTreatment.TriangularSupply
                => (VatTurnoverDecision.Exclude, "Доставка като посредник в тристранна операция – проверете мястото на изпълнение."),
            VatTreatment.DistanceSales
                => (VatTurnoverDecision.RequiresReview, "Дистанционна продажба: проверете мястото на изпълнение и режима, приложим в държавата на потребление."),
            VatTreatment.Exempt
                => (VatTurnoverDecision.RequiresReview, "Освободена доставка: финансовите, застрахователните и имотните доставки се включват само при условията на чл. 168в; съпътстващите се изключват."),
            VatTreatment.Article140
                => (VatTurnoverDecision.RequiresReview, "Доставка по специално основание: потвърдете дали е с място на изпълнение в страната и с право на данъчен кредит."),
            _ => (VatTurnoverDecision.RequiresReview, "Не е определена автоматична класификация по чл. 168в ЗДДС."),
        };
    }

    public static VatTurnoverOverview Calculate(int year, IEnumerable<Document> documents, IEnumerable<VatTurnoverAdjustment>? adjustments = null)
    {
        var nationalThreshold = ThresholdForYear(year);
        var events = new List<VatTurnoverEvent>();
        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);

        foreach (var document in documents.Where(x => x.Direction == DocumentDirection.Sale && x.Status != DocumentStatus.Draft))
        {
            var (decision, reason) = Classify(document);
            var amount = document.NetAmount * document.Sign;

            // A posted document contributes on its tax-event date.
            if (document.TaxEventDate >= start && document.TaxEventDate <= end &&
                (document.Status == DocumentStatus.Posted || document.Status == DocumentStatus.Cancelled))
            {
                events.Add(new VatTurnoverEvent(
                    document.TaxEventDate, amount, decision,
                    $"{DocumentTypeName(document)} {document.Number}",
                    $"{DocumentTypeName(document)} № {document.Number}", document.Id, null,
                    reason, document.VatTurnoverNote));
            }

            // Cancellation is a separate negative event on its effective cancellation date.
            // If cancellation and original event are in the same year, they net to zero but the
            // original crossing date remains visible for the registration duty that arose then.
            if (document.Status == DocumentStatus.Cancelled && document.CancelledOn is { } cancelledOn &&
                cancelledOn >= start && cancelledOn <= end)
            {
                events.Add(new VatTurnoverEvent(
                    cancelledOn, -amount, decision,
                    $"Анулиране на {DocumentTypeName(document)} {document.Number}",
                    $"Анулиране № {document.Number}", document.Id, null,
                    "Обратен запис при анулиране; проверете периода на данъчното събитие.",
                    document.VatTurnoverNote));
            }
        }

        foreach (var adjustment in (adjustments ?? Array.Empty<VatTurnoverAdjustment>())
                     .Where(x => x.Date >= start && x.Date <= end))
        {
            var decision = adjustment.Decision switch
            {
                VatTurnoverManualDecision.Include => VatTurnoverDecision.Include,
                VatTurnoverManualDecision.Exclude => VatTurnoverDecision.Exclude,
                _ => VatTurnoverDecision.RequiresReview,
            };
            events.Add(new VatTurnoverEvent(
                adjustment.Date, adjustment.Amount, decision,
                adjustment.Description, "Ръчно събитие", null, adjustment.Id,
                adjustment.LegalBasis ?? "Ръчно събитие извън продажбен документ.",
                adjustment.EvidenceReference));
        }

        var ordered = events.OrderBy(x => x.Date)
            .ThenBy(x => x.DocumentId ?? int.MaxValue)
            .ThenBy(x => x.AdjustmentId ?? int.MaxValue).ToList();
        var included = 0m;
        var lower = 0m;
        var upper = 0m;
        DateOnly? confirmedDate = null;
        DateOnly? potentialDate = null;
        foreach (var item in ordered)
        {
            switch (item.Decision)
            {
                case VatTurnoverDecision.Include:
                    included += item.Amount;
                    lower += item.Amount;
                    upper += item.Amount;
                    break;
                case VatTurnoverDecision.RequiresReview:
                    lower += Math.Min(item.Amount, 0m);
                    upper += Math.Max(item.Amount, 0m);
                    break;
            }

            if (confirmedDate is null && included > nationalThreshold)
                confirmedDate = item.Date;
            if (potentialDate is null && upper > nationalThreshold)
                potentialDate = item.Date;
        }

        var review = ordered.Where(x => x.Decision == VatTurnoverDecision.RequiresReview).ToList();
        // Gross value requiring review; negative reversals must not hide unresolved positive items.
        var reviewAmount = review.Sum(x => Math.Abs(x.Amount));
        var effective = confirmedDate?.AddDays(1);
        var deadline = confirmedDate?.AddDays(7);

        return new VatTurnoverOverview(
            year, nationalThreshold, included, lower, upper, reviewAmount, review.Count,
            confirmedDate, potentialDate, effective, deadline, ordered);
    }

    private static string DocumentTypeName(Document document) => document.Type switch
    {
        DocumentType.Invoice => "Фактура",
        DocumentType.DebitNote => "Дебитно известие",
        DocumentType.CreditNote => "Кредитно известие",
        DocumentType.Protocol => "Протокол",
        _ => document.Type.ToString(),
    };
}
