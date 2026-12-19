using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AccAI.Tests.Nomenclatures;

/// <summary>The original official files kept in docs/official-sources, read independently of the import scripts.</summary>
public static class OfficialSources
{
    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AccAIWeb.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException("AccAIWeb.sln not found above the test binaries.");
        }
    }

    public static string PathOf(string fileName) => Path.Combine(RepoRoot, "docs", "official-sources", fileName);

    public static string Sha256Of(string fileName) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathOf(fileName)))).ToLowerInvariant();

    /// <summary>
    /// The rows (cell texts) of the first HTML table that follows <paramref name="heading"/> in the State Gazette page.
    /// A deliberately simple reader, separate from tools/nomenclatures/import_zbdoo.py, so the tests check the shipped
    /// dataset against the original rather than against the importer.
    /// </summary>
    public static List<List<string>> GazetteTableAfter(string fileName, string heading)
    {
        var html = File.ReadAllText(PathOf(fileName));
        var text = Regex.Replace(html, "<[^>]+>", m => m.Value.StartsWith("<table", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("<tr", StringComparison.OrdinalIgnoreCase) ||
                                                        m.Value.StartsWith("</tr", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("<td", StringComparison.OrdinalIgnoreCase) ||
                                                        m.Value.StartsWith("</td", StringComparison.OrdinalIgnoreCase) || m.Value.StartsWith("</table", StringComparison.OrdinalIgnoreCase) ? m.Value : "");
        var plain = WebUtility.HtmlDecode(text);
        var at = plain.IndexOf(heading, StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException($"„{heading}“ not found in {fileName}.");
        var start = plain.IndexOf("<table", at, StringComparison.OrdinalIgnoreCase);
        var end = plain.IndexOf("</table", start, StringComparison.OrdinalIgnoreCase);
        var table = plain[start..end];
        var rows = new List<List<string>>();
        foreach (Match tr in Regex.Matches(table, "<tr[^>]*>(.*?)</tr", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            rows.Add(Regex.Matches(tr.Groups[1].Value, "<td[^>]*>(.*?)</td", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Select(td => Regex.Replace(td.Groups[1].Value, @"\s+", " ").Trim()).ToList());
        return rows;
    }

    public const string Kid2025 = "kid-2025-dv106-2024-idMat231271.html";
    public const string Zbdoo2026 = "zbdoo-2026-dv68-idMat244982.html";
    public const string Nkpd2026 = "list-of-occupations-01-01-2026.pdf";
    public const string Mrz2027 = "pms-235-2026-mrz-2027-dv100-idMat247238.html";
}
