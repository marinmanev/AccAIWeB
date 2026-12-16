using AccAI.Core.Entities;

namespace AccAI.Web.Components.Shared;

/// <summary>Bulgarian names for values shown in lists and drop-downs.</summary>
public static class Labels
{
    public static string Status(DocumentStatus s) => s switch
    {
        DocumentStatus.Draft => "чернова",
        DocumentStatus.Posted => "осчетоводен",
        DocumentStatus.Cancelled => "анулиран",
        _ => s.ToString(),
    };

    public static string Payment(PaymentMethod m) => m switch
    {
        PaymentMethod.BankTransfer => "По банков път",
        PaymentMethod.Cash => "В брой",
        PaymentMethod.Card => "С карта",
        PaymentMethod.Offset => "Прихващане",
        _ => m.ToString(),
    };

    public static string Treatment(VatTreatment t) => t switch
    {
        VatTreatment.Standard => "Облагаема доставка в страната",
        VatTreatment.Export => "Износ / 0% по глава трета",
        VatTreatment.IntraEuSupply => "ВОД (чл. 7)",
        VatTreatment.Article140 => "Доставка по чл. 140, 146, 173",
        VatTreatment.EuServices => "Услуга по чл. 21, ал. 2 (ЕС)",
        VatTreatment.DistanceSales => "Чл. 69, ал. 2 / дистанционни продажби",
        VatTreatment.Exempt => "Освободена доставка",
        VatTreatment.TriangularSupply => "Посредник в тристранна операция",
        VatTreatment.NoCredit => "Без право на данъчен кредит",
        VatTreatment.PartialCredit => "С право на частичен данъчен кредит",
        VatTreatment.IntraEuAcquisition => "ВОП (самоначисляване с протокол)",
        VatTreatment.ReverseCharge => "Обратно начисляване по чл. 82 (протокол)",
        VatTreatment.TriangularAcquisition => "Придобиване в тристранна операция",
        _ => t.ToString(),
    };
}
