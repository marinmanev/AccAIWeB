using AccAI.Core.Entities;

namespace AccAI.Core.Documents;

public static class DocumentValidator
{
    public static readonly decimal[] AllowedVatRates = { 20m, 9m, 0m };

    /// <summary>Sales treatments are 0 and 10–19, purchase treatments 0 and 20–29 (see <see cref="VatTreatment"/>).</summary>
    public static bool VatTreatmentAllowed(DocumentDirection direction, VatTreatment t) =>
        t == VatTreatment.Standard || (direction == DocumentDirection.Sale ? (int)t is >= 10 and < 20 : (int)t is >= 20 and < 30);

    public static IReadOnlyList<string> Validate(Document doc, Company company)
    {
        var errors = new List<string>();

        if (doc.ContactId == 0) errors.Add("Изберете контрагент.");
        // Values read from the database or a form are checked against the enums; an unknown value never passes.
        if (!Enum.IsDefined(doc.Direction)) errors.Add("Невалидна посока на документа (продажба/покупка).");
        if (!Enum.IsDefined(doc.Type)) errors.Add("Невалиден вид документ.");
        if (!Enum.IsDefined(doc.PaymentMethod)) errors.Add("Невалиден начин на плащане.");
        if (!Enum.IsDefined(doc.VatTreatment)) errors.Add("Невалидно третиране по ЗДДС.");
        else if (Enum.IsDefined(doc.Direction) && !VatTreatmentAllowed(doc.Direction, doc.VatTreatment))
            errors.Add(doc.Direction == DocumentDirection.Sale
                ? "Избраното третиране по ЗДДС се отнася за покупки, а документът е продажба."
                : "Избраното третиране по ЗДДС се отнася за продажби, а документът е покупка.");
        if (doc.Lines.Count == 0) errors.Add("Документът няма редове.");
        if (!Enum.IsDefined(typeof(VatTurnoverOverride), doc.VatTurnoverOverride))
            errors.Add("Изберете валидна класификация на оборота по чл. 168в ЗДДС.");
        if (doc.Direction == DocumentDirection.Sale &&
            doc.VatTurnoverOverride is VatTurnoverOverride.Include or VatTurnoverOverride.Exclude &&
            string.IsNullOrWhiteSpace(doc.VatTurnoverNote))
            errors.Add("При ръчно включване или изключване на документ от оборота по чл. 168в посочете основание.");
        if (doc.Direction == DocumentDirection.Purchase && doc.VatTurnoverOverride != VatTurnoverOverride.Automatic)
            errors.Add("Класификацията на оборота по чл. 168в се използва само за продажбени документи.");
        if (doc.Direction == DocumentDirection.Sale)
        {
            if (doc.VatTreatment == VatTreatment.IntraEuSupply)
            {
                // ЗДДС art. 113(5): for intra-Community supplies, including advance payments,
                // the invoice deadline is the 15th of the month after the tax event month.
                var intraEuDeadline = new DateOnly(doc.TaxEventDate.Year, doc.TaxEventDate.Month, 1)
                    .AddMonths(1).AddDays(14);
                if (doc.IssueDate > intraEuDeadline)
                    errors.Add($"При вътреобщностна доставка фактурата се издава най-късно до 15-о число на следващия месец ({intraEuDeadline:dd.MM.yyyy}) по чл. 113, ал. 5 ЗДДС.");
            }
            else if (doc.IssueDate > doc.TaxEventDate.AddDays(5))
            {
                errors.Add("Фактурата трябва да се издаде до 5 дни от данъчното събитие (чл. 113, ал. 4 ЗДДС).");
            }
        }

        if (doc.Type is DocumentType.CreditNote or DocumentType.DebitNote && doc.RelatedDocumentId is null)
            errors.Add("Известието трябва да е към фактура.");

        if (doc.Direction == DocumentDirection.Sale && doc.Type != DocumentType.Protocol && !InvoiceNumber.IsValid(doc.Number))
            errors.Add("Номерът трябва да е 10 цифри.");
        if (doc.Direction == DocumentDirection.Purchase && string.IsNullOrWhiteSpace(doc.Number))
            errors.Add("Въведете номера на документа на доставчика.");

        for (int i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var n = i + 1;
            if (string.IsNullOrWhiteSpace(line.Description)) errors.Add($"Ред {n}: липсва описание.");
            if (line.Quantity <= 0) errors.Add($"Ред {n}: количеството трябва да е положително.");
            if (line.UnitPrice < 0) errors.Add($"Ред {n}: цената не може да е отрицателна.");
            if (line.DiscountPercent is < 0 or > 100) errors.Add($"Ред {n}: отстъпката е между 0 и 100%.");
            if (!AllowedVatRates.Contains(line.VatRate)) errors.Add($"Ред {n}: ставка ДДС {line.VatRate}% не е позволена.");
            if (line.VatRate == 9m && (line.ReducedVatCategory == ReducedVatCategory.None ||
                                      !Enum.IsDefined(typeof(ReducedVatCategory), line.ReducedVatCategory)))
                errors.Add($"Ред {n}: ставката 9% изисква основание по чл. 66а ЗДДС (настаняване, книги/периодика или стоки от приложение № 4).");
            if (!Enum.IsDefined(line.ReducedVatCategory)) errors.Add($"Ред {n}: невалидно основание за намалена ставка.");
            else if (line.VatRate != 9m && line.ReducedVatCategory != ReducedVatCategory.None)
                errors.Add($"Ред {n}: основание за намалена ставка може да се посочи само при 9% ДДС.");
            if (line.AccountId == 0) errors.Add($"Ред {n}: изберете сметка.");
        }

        if (doc.Direction == DocumentDirection.Sale)
        {
            if (!company.IsVatRegistered && doc.Lines.Any(l => l.VatRate != 0))
                errors.Add("Фирмата не е регистрирана по ЗДДС и не може да начислява ДДС.");
            if (doc.Lines.Any(l => l.VatRate == 0) && string.IsNullOrWhiteSpace(doc.VatExemptionReason))
                errors.Add("При 0% ДДС посочете основание (напр. чл. 113, ал. 9 ЗДДС).");
        }

        ValidateVatTreatment(doc, company, errors);
        return errors;
    }

    public static readonly VatTreatment[] SalesTreatments =
    {
        VatTreatment.Standard, VatTreatment.Export, VatTreatment.IntraEuSupply, VatTreatment.Article140,
        VatTreatment.EuServices, VatTreatment.DistanceSales, VatTreatment.Exempt, VatTreatment.TriangularSupply,
    };

    public static readonly VatTreatment[] PurchaseTreatments =
    {
        VatTreatment.Standard, VatTreatment.NoCredit, VatTreatment.PartialCredit, VatTreatment.IntraEuAcquisition,
        VatTreatment.ReverseCharge, VatTreatment.TriangularAcquisition,
    };

    /// <summary>Treatments where the supply is not taxed in Bulgaria, so every line must be at 0%.</summary>
    public static bool IsZeroRated(VatTreatment t) => t is VatTreatment.Export or VatTreatment.IntraEuSupply
        or VatTreatment.Article140 or VatTreatment.EuServices or VatTreatment.DistanceSales or VatTreatment.Exempt
        or VatTreatment.TriangularSupply or VatTreatment.TriangularAcquisition;

    /// <summary>Suggests a treatment from the counterparty's country.</summary>
    public static VatTreatment SuggestTreatment(DocumentDirection direction, Contact? contact)
    {
        if (contact is null || string.Equals(contact.Country, "BG", StringComparison.OrdinalIgnoreCase)) return VatTreatment.Standard;
        if (direction == DocumentDirection.Purchase)
            return contact.IsEu ? VatTreatment.IntraEuAcquisition : VatTreatment.Standard;
        return contact.IsEu ? (string.IsNullOrWhiteSpace(contact.VatNumber) ? VatTreatment.Standard : VatTreatment.IntraEuSupply)
            : VatTreatment.Export;
    }

    private static void ValidateVatTreatment(Document doc, Company company, List<string> errors)
    {
        var t = doc.VatTreatment;
        if (t == VatTreatment.Standard) return;
        var allowed = doc.Direction == DocumentDirection.Sale ? SalesTreatments : PurchaseTreatments;
        if (!allowed.Contains(t)) { errors.Add("Видът на доставката за ДДС не е позволен за този документ."); return; }
        if (!company.IsVatRegistered && t is not (VatTreatment.NoCredit or VatTreatment.Exempt))
            errors.Add("Фирмата не е регистрирана по ЗДДС.");
        if (IsZeroRated(t) && doc.Lines.Any(l => l.VatRate != 0))
            errors.Add("За този вид доставка всички редове трябва да са с 0% ДДС.");
        if (doc.IsSelfAssessed && doc.Lines.All(l => l.VatRate == 0))
            errors.Add("При обратно начисляване посочете ставката на ДДС, която самоначислявате.");
        if (t is VatTreatment.IntraEuSupply or VatTreatment.EuServices or VatTreatment.TriangularSupply or VatTreatment.IntraEuAcquisition
            && doc.Contact is { } c && (!c.IsEu || string.IsNullOrWhiteSpace(c.VatNumber)))
            errors.Add("Контрагентът трябва да е от друга държава в ЕС и да има ДДС номер.");
    }
}

public static class InvoiceNumber
{
    public const int Length = 10;

    public static bool IsValid(string? number) =>
        number is { Length: Length } && number.All(char.IsDigit) && number != new string('0', Length);

    public static string Format(long value) => value.ToString().PadLeft(Length, '0');

    public static string Next(string? last) =>
        Format(string.IsNullOrEmpty(last) ? 1 : long.Parse(last) + 1);
}
