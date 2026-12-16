using AccAI.Core.Entities;

namespace AccAI.Core.Ledger;

/// <summary>
/// Starter chart based on the Bulgarian national chart of accounts (Национален сметкоплан).
/// It covers the accounts most small companies use. Firms add their own analytical accounts on top.
/// </summary>
public static class ChartOfAccountsTemplate
{
    public sealed record Item(string Code, string Name, AccountType Type, bool RequiresContact = false, string? ParentCode = null);

    public static IReadOnlyList<Item> Items { get; } = new List<Item>
    {
        // Раздел 1: Сметки за капитал
        new("101", "Основен капитал", AccountType.Passive),
        new("117", "Други резерви", AccountType.Passive),
        new("121", "Неразпределена печалба от минали години", AccountType.Passive),
        new("122", "Непокрита загуба от минали години", AccountType.Active),
        new("123", "Печалби и загуби от текущата година", AccountType.ActivePassive),
        new("152", "Получени дългосрочни заеми", AccountType.Passive, true),
        new("159", "Други заеми и дългове", AccountType.Passive, true),

        // Раздел 2: Сметки за дълготрайни активи
        new("201", "Земи (терени)", AccountType.Active),
        new("203", "Сгради", AccountType.Active),
        new("204", "Машини, производствено оборудване и апаратура", AccountType.Active),
        new("205", "Съоръжения", AccountType.Active),
        new("206", "Транспортни средства", AccountType.Active),
        new("207", "Стопански инвентар", AccountType.Active),
        new("214", "Програмни продукти", AccountType.Active),
        new("241", "Амортизация на дълготрайни материални активи", AccountType.Passive),
        new("242", "Амортизация на дълготрайни нематериални активи", AccountType.Passive),

        // Раздел 3: Сметки за материални запаси
        new("301", "Доставки", AccountType.Active, true),
        new("302", "Материали", AccountType.Active),
        new("303", "Продукция", AccountType.Active),
        new("304", "Стоки", AccountType.Active),

        // Раздел 4: Сметки за разчети
        new("401", "Доставчици", AccountType.Passive, true),
        new("402", "Вземания по аванси от доставчици", AccountType.Active, true),
        new("411", "Клиенти", AccountType.Active, true),
        new("412", "Задължения по аванси от клиенти", AccountType.Passive, true),
        new("421", "Персонал", AccountType.Passive),
        new("422", "Подотчетни лица", AccountType.ActivePassive, true),
        new("452", "Разчети за данъци от печалбата", AccountType.ActivePassive),
        new("453", "Разчети за данък върху добавената стойност", AccountType.ActivePassive),
        new("4531", "Начислен ДДС за покупките", AccountType.Active, ParentCode: "453"),
        new("4532", "Начислен ДДС за продажбите", AccountType.Passive, ParentCode: "453"),
        new("4538", "ДДС за внасяне / възстановяване", AccountType.ActivePassive, ParentCode: "453"),
        new("454", "Разчети за данъци върху доходите на физически лица", AccountType.Passive),
        new("461", "Разчети с осигурителни организации", AccountType.Passive),
        new("4611", "Разчети за ДОО", AccountType.Passive, ParentCode: "461"),
        new("4612", "Разчети за здравно осигуряване", AccountType.Passive, ParentCode: "461"),
        new("4613", "Разчети за ДЗПО", AccountType.Passive, ParentCode: "461"),
        new("498", "Други дебитори", AccountType.Active, true),
        new("499", "Други кредитори", AccountType.Passive, true),

        // Раздел 5: Финансови сметки
        new("501", "Каса в национална валута", AccountType.Active),
        new("502", "Каса във валута", AccountType.Active),
        new("503", "Разплащателна сметка в национална валута", AccountType.Active),
        new("504", "Разплащателна сметка във валута", AccountType.Active),

        // Раздел 6: Сметки за разходи
        new("601", "Разходи за материали", AccountType.Active),
        new("602", "Разходи за външни услуги", AccountType.Active),
        new("603", "Разходи за амортизация", AccountType.Active),
        new("604", "Разходи за възнаграждения", AccountType.Active),
        new("605", "Разходи за осигуровки", AccountType.Active),
        new("609", "Други разходи", AccountType.Active),
        new("621", "Разходи за лихви", AccountType.Active),
        new("691", "Разходи за данъци от печалбата", AccountType.Active),
        new("629", "Други финансови разходи", AccountType.Active),

        // Раздел 7: Сметки за приходи
        new("701", "Приходи от продажби на продукция", AccountType.Passive),
        new("702", "Приходи от продажби на стоки", AccountType.Passive),
        new("703", "Приходи от продажби на услуги", AccountType.Passive),
        new("709", "Други приходи", AccountType.Passive),
        new("721", "Приходи от лихви", AccountType.Passive),
        new("729", "Други финансови приходи", AccountType.Passive),
    };

    /// <summary>Builds the company's accounts. Accounts that have children become group accounts.</summary>
    public static List<Account> CreateFor(int companyId)
    {
        var parents = Items.Where(i => i.ParentCode != null).Select(i => i.ParentCode!).ToHashSet();
        return Items.Select(i => new Account
        {
            CompanyId = companyId,
            Code = i.Code,
            Name = i.Name,
            Type = i.Type,
            RequiresContact = i.RequiresContact,
            AllowPosting = !parents.Contains(i.Code),
        }).ToList();
    }

    /// <summary>Codes used by automatic posting rules.</summary>
    public static class Codes
    {
        public const string Customers = "411";
        public const string Suppliers = "401";
        public const string VatOnPurchases = "4531";
        public const string VatOnSales = "4532";
        public const string Cash = "501";
        public const string Bank = "503";
        public const string Staff = "421";
        public const string PersonalIncomeTax = "454";
        public const string SocialSecurity = "4611";
        public const string HealthInsurance = "4612";
        public const string SupplementaryPension = "4613";
        public const string Salaries = "604";
        public const string SocialCosts = "605";
        public const string ProfitTax = "452";
        public const string ProfitTaxExpense = "691";
        public const string CurrentResult = "123";
        public const string RetainedEarnings = "121";
        public const string AccumulatedLoss = "122";
    }
}
