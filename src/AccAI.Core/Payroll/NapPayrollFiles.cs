using System.Globalization;
using System.Text;

namespace AccAI.Core.Payroll;

/// <summary>One person's line in the Д1 file (Декларация образец 1).</summary>
public sealed record D1Record(
    int Month, int Year, string EmployerCode, string Egn, string LastName, string Initials, int InsuredType,
    int FirstDay, int LastDay, int DaysWithContributions, int DaysSick, int DaysChildCare, int DaysWithoutContributions,
    int DaysUnpaidLeaveCounted, int DaysSickEmployer, int StatutoryHours, int DailyHours, int HoursWorked, int OvertimeHours,
    int QualificationGroup, string ActivityCode, string MainActivityNumber,
    decimal InsurableIncome, decimal ErDooPercent, decimal EeDooPercent, decimal ErHealthPercent, decimal EeHealthPercent,
    decimal AccidentPercent, decimal ErUpfPercent, decimal EeUpfPercent,
    decimal Gross, decimal GuaranteePercent, decimal TaxableIncome, decimal Tax, decimal Net, int CorrectionCode = 0);

/// <summary>One payment block of the Д6 file (Декларация образец 6): payment type 5 for contributions, 8 for tax.</summary>
public sealed record D6Block(int Month, int Year, DateOnly PaymentDate, int PaymentType,
    decimal Doo, decimal TeachersFund, decimal Upf, decimal Ppf, decimal Health, decimal Guarantee, decimal Tax, decimal AdvanceTax,
    int CorrectionFlag = 0);

public sealed record D6Header(string EmployerCode, string EmployerName, string? Email, string? Phone);

/// <summary>
/// The NAP text files for declarations 1 and 6, per NAP's published layouts:
/// EMPL2021.TXT (Д1, data after 31.12.2020) and NRA62007.TXT (Д6, Заповед ЗЦУ-8/02.01.2013).
/// Comma separated, text in double quotes and upper case, decimal point, CP1251, CRLF per record, CTRL+Z at the end.
/// </summary>
public static class NapPayrollFiles
{
    public const string D1FileName = "EMPL2021.TXT";
    public const string D6FileName = "NRA62007.TXT";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static byte[] D1(IEnumerable<D1Record> records) =>
        Encode(records.Select(r => string.Join(",", new[]
        {
            Int(r.Month), Int(r.Year), Text(r.EmployerCode), Text(r.Egn), Int(0), Text(r.LastName, 25), Text(r.Initials, 2),
            Int(r.InsuredType),
            Int(r.FirstDay), Int(r.LastDay), "0", "0", "0", "0", "0", "0", "0", "0",          // positions 1-5 of т. 14/15
            Text(TotalDays(r)),                                                                 // т. 16, 4 positions
            Int(r.DaysWithContributions), Int(r.DaysSick), Int(r.DaysChildCare), Int(r.DaysWithoutContributions),
            Int(r.DaysUnpaidLeaveCounted), Int(r.DaysSickEmployer), Int(r.HoursWorked), Int(r.OvertimeHours),
            Int(Group(r)), Text(ActivityCode(r), 4), Int(MainActivityRow(r)),
            Text("0000"),                                                                       // т. 13, no summed working time
            Amount(0), Amount(0),                                                               // т. 17, 18
            Amount(r.InsurableIncome), Amount(r.ErDooPercent), Amount(r.EeDooPercent),
            Amount(r.ErHealthPercent), Amount(r.EeHealthPercent), Amount(r.AccidentPercent),
            Amount(0), Amount(0),                                                               // УчПФ, ППФ
            Amount(r.ErUpfPercent), Amount(r.EeUpfPercent),
            Amount(0), Amount(0),                                                               // т. 27, 28
            Amount(r.Gross), Amount(r.GuaranteePercent), Amount(r.TaxableIncome), Amount(r.Tax), Amount(r.Net),
            Int(0),                                                                             // осигурителна каса
            Int(r.CorrectionCode),
            Text(""),                                                                           // флаг за източник (optional)
        })));

    /// <summary>
    /// т. 12.1: the column of the qualification group in the appendix to the State Social Security Budget Act (1–9).
    /// Наредба № Н-13, приложение № 1, указания към т. 12.1 (ДВ, бр. 15 от 2024 г.). No default: a missing group stops the file.
    /// </summary>
    public static int Group(D1Record r) => r.QualificationGroup is >= 1 and <= 9 ? r.QualificationGroup
        : throw new InvalidDataException($"Д1, т. 12.1: квалификационната група на {r.Egn} е {r.QualificationGroup}; допустими са 1–9.");

    /// <summary>т. 12.2: the 4-digit activity code. Never padded or guessed.</summary>
    public static string ActivityCode(D1Record r) => r.ActivityCode.Length == 4 && r.ActivityCode.All(char.IsAsciiDigit) ? r.ActivityCode
        : throw new InvalidDataException($"Д1, т. 12.2: кодът на икономическата дейност „{r.ActivityCode}“ не е 4-значен.");

    /// <summary>
    /// т. 12.3: "номерът на реда, в който е определена основната икономическа дейност на осигурителя, съгласно закона за
    /// бюджета на ДОО за съответната година" (Наредба № Н-13, приложение № 1, ДВ, бр. 15 от 2024 г.). Code 99 is for
    /// budget enterprises and condominium officers. An empty or non-numeric value is an error, never written as 0.
    /// </summary>
    public static int MainActivityRow(D1Record r) => int.TryParse(r.MainActivityNumber.Trim(), NumberStyles.None, Inv, out var n) && n is >= 1 and <= 99 ? n
        : throw new InvalidDataException($"Д1, т. 12.3: поредният номер на основната икономическа дейност „{r.MainActivityNumber}“ не е номер на ред от приложението към ЗБДОО.");

    /// <summary>Total days (2 digits), statutory hours (1) and daily contracted hours (1).</summary>
    public static string TotalDays(D1Record r)
    {
        var days = r.DaysWithContributions + r.DaysSick + r.DaysChildCare + r.DaysWithoutContributions + r.DaysUnpaidLeaveCounted + r.DaysSickEmployer;
        return $"{days:00}{r.StatutoryHours % 10}{r.DailyHours % 10}";
    }

    public static byte[] D6(D6Header header, IReadOnlyList<D6Block> blocks)
    {
        if (blocks.Count is < 1 or > 4) throw new ArgumentException("Д6 holds one to four payment blocks.", nameof(blocks));
        var fields = new List<string>
        {
            Text(header.EmployerCode), Text(header.EmployerName, 60), Int(0),
            Text(header.Email ?? "", 50, upper: false), Text(Digits(header.Phone), 20), Text(""),
        };
        for (int i = 0; i < 4; i++)
        {
            if (i < blocks.Count)
            {
                var b = blocks[i];
                fields.AddRange(new[]
                {
                    b.Month.ToString("00", Inv), Int(b.Year), b.PaymentDate.ToString("dd/MM/yyyy", Inv), Int(b.CorrectionFlag), Int(b.PaymentType),
                    Amount(b.Doo), Amount(b.TeachersFund), Amount(b.Upf), Amount(b.Ppf), Amount(b.Health), Amount(b.Guarantee),
                    Amount(b.Tax), Amount(b.AdvanceTax),
                });
            }
            else fields.AddRange(Enumerable.Repeat("", 13)); // Empty block: separators stay, values empty.
        }
        fields.Add(Text(""));
        return Encode(new[] { string.Join(",", fields) });
    }

    private static byte[] Encode(IEnumerable<string> lines)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(l).Append("\r\n");
        sb.Append('\u001A');
        return Encoding.GetEncoding(1251).GetBytes(sb.ToString());
    }

    private static string Int(int v) => v.ToString(Inv);
    private static string Amount(decimal v) => decimal.Round(Math.Abs(v), 2, MidpointRounding.AwayFromZero).ToString("0.00", Inv);
    private static string Digits(string? s) => new((s ?? "").Where(char.IsDigit).ToArray());

    /// <summary>Double-quoted text without quotes or commas, upper case, cut to the field size.</summary>
    public static string Text(string value, int max = int.MaxValue, bool upper = true)
    {
        var clean = value.Replace("\"", "").Replace("„", "").Replace("“", "").Replace(",", " ").Trim();
        if (upper) clean = clean.ToUpper(new CultureInfo("bg-BG"));
        if (clean.Length > max) clean = clean[..max];
        return $"\"{clean}\"";
    }
}
