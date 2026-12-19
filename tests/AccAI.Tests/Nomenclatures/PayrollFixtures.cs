using AccAI.Core.Entities;

namespace AccAI.Tests.Nomenclatures;

/// <summary>Real codes from the official nomenclatures used across the payroll tests.</summary>
public static class PayrollFixtures
{
    /// <summary>КИД-2025 69.20 Счетоводни и одиторски дейности – row 70 of Appendices 1/1A, division 69 of Appendices 2/2A (0,4%).</summary>
    public const string Activity = "6920";
    public const string ActivityRow = "70";
    /// <summary>НКПД 2411 6004 Счетоводител – class 2 (Специалисти).</summary>
    public const string Accountant = "24116004";

    public static Company Company(string activity = Activity, string row = ActivityRow) =>
        new() { Id = 1, Name = "Тест ЕООД", ActivityCode = activity, MainActivityNumber = row };

    public static Employee Employee(int companyId = 1, string nkpd = Accountant, decimal salary = 2000m, DateOnly? start = null, int hours = 8) => new()
    {
        CompanyId = companyId, FirstName = "Мария", MiddleName = "Петрова", LastName = "Георгиева", Egn = "7501020018",
        Position = "Счетоводител", NkpdCode = nkpd, StartDate = start ?? new DateOnly(2026, 1, 1), BaseSalary = salary, HoursPerDay = hours,
    };
}
