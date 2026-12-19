namespace AccAI.Core.Payroll;

/// <summary>Bulgarian working days: weekends and official holidays (чл. 154 КТ) are days off.</summary>
public static class WorkCalendar
{
    private static readonly (int Month, int Day)[] Fixed =
    {
        (1, 1), (3, 3), (5, 1), (5, 6), (5, 24), (9, 6), (9, 22), (12, 24), (12, 25), (12, 26),
    };

    // One-off non-working days declared by the Council of Ministers for the euro changeover.
    // They are not annual statutory holidays and must not be repeated in later years.
    private static readonly DateOnly[] OneOffNonWorkingDays =
    {
        new(2025, 12, 31),
        new(2026, 1, 2),
    };

    /// <summary>Orthodox Easter Sunday (Julian computus, shifted to the Gregorian calendar; valid 1900-2099).</summary>
    public static DateOnly OrthodoxEaster(int year)
    {
        int a = year % 4, b = year % 7, c = year % 19;
        int d = (19 * c + 15) % 30;
        int e = (2 * a + 4 * b - d + 34) % 7;
        int month = (d + e + 114) / 31;
        int day = (d + e + 114) % 31 + 1;
        return new DateOnly(year, month, day).AddDays(13);
    }

    public static HashSet<DateOnly> Holidays(int year)
    {
        var days = new HashSet<DateOnly>(OneOffNonWorkingDays.Where(d => d.Year == year));
        var easter = OrthodoxEaster(year);
        // Good Friday to Easter Monday.
        for (int i = -2; i <= 1; i++) days.Add(easter.AddDays(i));

        // A fixed holiday on a weekend moves to the next working day (чл. 154, ал. 2 КТ).
        foreach (var (m, d) in Fixed)
        {
            var date = new DateOnly(year, m, d);
            days.Add(date);
        }
        foreach (var (m, d) in Fixed)
        {
            var date = new DateOnly(year, m, d);
            if (!IsWeekend(date)) continue;
            var next = date.AddDays(1);
            while (IsWeekend(next) || days.Contains(next)) next = next.AddDays(1);
            days.Add(next);
        }
        return days;
    }

    public static bool IsWeekend(DateOnly d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public static bool IsWorkingDay(DateOnly d) => !IsWeekend(d) && !Holidays(d.Year).Contains(d);

    public static List<DateOnly> WorkingDays(int year, int month)
    {
        var holidays = Holidays(year);
        var result = new List<DateOnly>();
        for (var d = new DateOnly(year, month, 1); d.Month == month; d = d.AddDays(1))
            if (!IsWeekend(d) && !holidays.Contains(d)) result.Add(d);
        return result;
    }
}
