using System.Text.RegularExpressions;

namespace AccAI.Core.Regulatory;

public enum DiffOp { Same, Removed, Added }

public sealed record DiffSegment(DiffOp Op, string Text);

/// <summary>Compares two redactions of a text word by word (longest common subsequence).</summary>
public static partial class RedactionComparer
{
    [GeneratedRegex(@"\S+")] private static partial Regex Words();

    public static List<DiffSegment> Compare(string? oldText, string? newText, int maxWords = 20000)
    {
        var a = Words().Matches(oldText ?? "").Select(m => m.Value).Take(maxWords).ToArray();
        var b = Words().Matches(newText ?? "").Select(m => m.Value).Take(maxWords).ToArray();

        // Common prefix and suffix first: amendments usually touch a small part of a long text.
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;
        var ma = a[prefix..(a.Length - suffix)];
        var mb = b[prefix..(b.Length - suffix)];

        var ops = new List<(DiffOp, string)>();
        ops.AddRange(a[..prefix].Select(w => (DiffOp.Same, w)));
        if ((long)ma.Length * mb.Length > 25_000_000)
        {
            // Too large for a full table: show the middle as removed and added.
            ops.AddRange(ma.Select(w => (DiffOp.Removed, w)));
            ops.AddRange(mb.Select(w => (DiffOp.Added, w)));
        }
        else ops.AddRange(Lcs(ma, mb));
        ops.AddRange(a[(a.Length - suffix)..].Select(w => (DiffOp.Same, w)));

        var result = new List<DiffSegment>();
        foreach (var (op, w) in ops)
        {
            if (result.Count > 0 && result[^1].Op == op) result[^1] = result[^1] with { Text = result[^1].Text + " " + w };
            else result.Add(new DiffSegment(op, w));
        }
        return result;
    }

    private static IEnumerable<(DiffOp, string)> Lcs(string[] a, string[] b)
    {
        var t = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                t[i, j] = a[i] == b[j] ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
        int x = 0, y = 0;
        var list = new List<(DiffOp, string)>();
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y]) { list.Add((DiffOp.Same, a[x])); x++; y++; }
            else if (t[x + 1, y] >= t[x, y + 1]) list.Add((DiffOp.Removed, a[x++]));
            else list.Add((DiffOp.Added, b[y++]));
        }
        while (x < a.Length) list.Add((DiffOp.Removed, a[x++]));
        while (y < b.Length) list.Add((DiffOp.Added, b[y++]));
        return list;
    }

    /// <summary>
    /// Applies "думите „X“ се заменят с „Y“" to a previous redaction. Returns null when X does not occur exactly once,
    /// so an ambiguous amendment is never applied by guess.
    /// </summary>
    public static string? ApplyReplacement(string previous, string oldWords, string newWords)
    {
        var first = previous.IndexOf(oldWords, StringComparison.Ordinal);
        if (first < 0 || previous.IndexOf(oldWords, first + oldWords.Length, StringComparison.Ordinal) >= 0) return null;
        return previous[..first] + newWords + previous[(first + oldWords.Length)..];
    }
}
