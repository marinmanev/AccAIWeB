namespace AccAI.Printing;

/// <summary>Writes amounts in Bulgarian words for the "Словом" line of an invoice, e.g. "сто двадесет и пет евро и 50 цента".</summary>
public static class AmountInWords
{
    private static readonly string[] Ones = { "", "едно", "две", "три", "четири", "пет", "шест", "седем", "осем", "девет" };
    private static readonly string[] Teens =
        { "десет", "единадесет", "дванадесет", "тринадесет", "четиринадесет", "петнадесет", "шестнадесет", "седемнадесет", "осемнадесет", "деветнадесет" };
    private static readonly string[] Tens = { "", "", "двадесет", "тридесет", "четиридесет", "петдесет", "шестдесет", "седемдесет", "осемдесет", "деветдесет" };
    private static readonly string[] Hundreds = { "", "сто", "двеста", "триста", "четиристотин", "петстотин", "шестстотин", "седемстотин", "осемстотин", "деветстотин" };

    private enum Gender { Neuter, Feminine, Masculine }

    public static string Euro(decimal amount)
    {
        if (amount < 0) return "минус " + Euro(-amount);
        amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var whole = (long)decimal.Truncate(amount);
        var cents = (int)((amount - whole) * 100);
        var text = $"{Number(whole)} евро";
        if (cents > 0) text += $" и {cents} {(cents == 1 ? "цент" : "цента")}";
        return char.ToUpper(text[0]) + text[1..];
    }

    /// <summary>A whole number in words, in the neuter form used with "евро".</summary>
    public static string Number(long n)
    {
        if (n == 0) return "нула";
        if (n >= 1_000_000_000_000) throw new ArgumentOutOfRangeException(nameof(n));

        var groups = new List<List<string>>();
        void Add(List<string> words) { if (words.Count > 0) groups.Add(words); }

        long billions = n / 1_000_000_000, millions = n / 1_000_000 % 1000, thousands = n / 1000 % 1000, rest = n % 1000;
        if (billions > 0) Add(Scale(billions, "милиард", "милиарда"));
        if (millions > 0) Add(Scale(millions, "милион", "милиона"));
        if (thousands == 1) Add(new() { "хиляда" });
        else if (thousands > 1) { var w = Group((int)thousands, Gender.Feminine); w.Add("хиляди"); Add(w); }
        Add(Group((int)rest, Gender.Neuter));

        // "и" joins the last group when it is a single word: "хиляда и сто", "две хиляди и пет".
        var parts = groups.Select(g => string.Join(' ', g)).ToList();
        if (groups.Count > 1 && groups[^1].Count == 1) parts[^1] = "и " + parts[^1];
        return string.Join(' ', parts);
    }

    private static List<string> Scale(long value, string one, string many)
    {
        if (value == 1) return new() { "един", one };
        var w = Group((int)value, Gender.Masculine);
        w.Add(many);
        return w;
    }

    /// <summary>Words for 0 to 999, with "и" before the last word: "сто двадесет и пет", "сто и пет".</summary>
    private static List<string> Group(int n, Gender gender)
    {
        var words = new List<string>();
        if (n == 0) return words;
        if (n >= 100) words.Add(Hundreds[n / 100]);
        int r = n % 100;
        if (r >= 20)
        {
            words.Add(Tens[r / 10]);
            if (r % 10 > 0) words.Add(Unit(r % 10, gender));
        }
        else if (r >= 10) words.Add(Teens[r - 10]);
        else if (r > 0) words.Add(Unit(r, gender));

        if (words.Count > 1) words.Insert(words.Count - 1, "и");
        return words;
    }

    private static string Unit(int d, Gender gender) => (d, gender) switch
    {
        (1, Gender.Feminine) => "една",
        (1, Gender.Masculine) => "един",
        (2, Gender.Masculine) => "два",
        _ => Ones[d],
    };
}
