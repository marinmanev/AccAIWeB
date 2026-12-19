using System.Globalization;
using System.Text.RegularExpressions;

namespace AccAI.Core.Regulatory;

/// <summary>Reads dates as Bulgarian legal texts write them: "1 януари 2027 г.", "01.01.2027 г.", "1.01.2027".</summary>
public static partial class BulgarianLegalDates
{
    private static readonly string[] Months =
        ["януари", "февруари", "март", "април", "май", "юни", "юли", "август", "септември", "октомври", "ноември", "декември"];

    /// <summary>A date pattern usable inside larger expressions. Group names: d, mon, m, y.</summary>
    public const string Pattern =
        @"(?<d>\d{1,2})(?:\s+(?<mon>януари|февруари|март|април|май|юни|юли|август|септември|октомври|ноември|декември)\s+|\.(?<m>\d{1,2})\.)(?<y>\d{4})";

    [GeneratedRegex(Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateRegex();

    public static DateOnly? FromMatch(Match m)
    {
        if (!int.TryParse(m.Groups["d"].Value, out var d) || !int.TryParse(m.Groups["y"].Value, out var y)) return null;
        int month;
        if (m.Groups["mon"].Success) month = Array.IndexOf(Months, m.Groups["mon"].Value.ToLowerInvariant()) + 1;
        else if (!int.TryParse(m.Groups["m"].Value, out month)) return null;
        if (month is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, month)) return null;
        return new DateOnly(y, month, d);
    }

    public static DateOnly? Parse(string text)
    {
        var m = DateRegex().Match(text);
        return m.Success ? FromMatch(m) : null;
    }

    public static List<DateOnly> All(string text) =>
        DateRegex().Matches(text).Select(FromMatch).Where(d => d is not null).Select(d => d!.Value).ToList();

    /// <summary>Parses "1 234,56" or "2300" or "620.20" into a decimal.</summary>
    public static decimal? Amount(string text)
    {
        var s = Regex.Replace(text, @"[\s\u00a0]", "");
        if (s.Contains(',')) s = s.Replace(".", "").Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
