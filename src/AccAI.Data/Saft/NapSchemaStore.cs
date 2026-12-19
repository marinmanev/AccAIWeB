using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace AccAI.Data.Saft;

/// <summary>Where the SAF-T schema comes from: the official file the user loaded, or the copy built into AccAI.</summary>
public sealed record SchemaInfo(bool UserLoaded, string Version, string Sha256, string? Path, DateTime? LoadedAt,
    string DeclaredVersion = "", bool MatchesBuiltIn = false);

/// <summary>
/// NAP publishes the official SAF-T schema on nra.bg. AccAI ships a copy (v1.0.3), but the user is asked to load the
/// official file by hand, so the export is always checked against the version NAP currently requires.
/// </summary>
/// <summary>
/// One SAF-T schema version and the submission dates it applies to. Which version a file must meet depends on the date it
/// is submitted to NAP, not on the reporting period: a corrective file for an earlier month is checked against the schema in
/// force on the day it is submitted.
/// </summary>
public sealed record SaftSchemaVersion(string Version, DateOnly? ValidFrom, DateOnly? ValidTo, string LegalBasis,
    string Source, bool ValidFromConfirmed, bool BuiltIn);

public static class SaftSchemaVersions
{
    public const string Order1797 = "Заповед № З-ЦУ-30-1797/13.10.2026 на изпълнителния директор на НАП (чл. 71к, ал. 4 ДОПК)";
    public const string OrderUrl = "https://intrastat.bg/docs/saf-t/zapoved-2026-izmenenie-v1.0.3.pdf";
    public const string NraPage = "https://nra.web.egov.bg/bg/proekti/sistema-za-schetovodno-otchitane/sistema-za-schetovodno-otchitane";
    public static readonly DateOnly LastChecked = new(2026, 12, 19);

    /// <summary>
    /// 1.0.2 applies to files submitted from 01.04.2026 (order З-ЦУ-30-359/27.02.2026) and 1.0.3 from 01.11.2026 (order 1797).
    /// Before 01.04.2026 version 1.0.1 applied; the date it started is not stated in those orders and is left open. NAP's
    /// archive page does not publish the 1.0.1 or 1.0.2 schema files, so AccAI ships neither: a file submitted before
    /// 01.11.2026 can be checked only after the official schema of that version is loaded.
    /// </summary>
    public static readonly IReadOnlyList<SaftSchemaVersion> All =
    [
        new("1.0.1", null, new DateOnly(2026, 3, 31),
            "Заповед № З-ЦУ-30-1085/25.07.2025, изм. с № З-ЦУ-30-1247/25.08.2025; заменена от 01.04.2026 със Заповед № З-ЦУ-30-359/27.02.2026",
            "https://nra.web.egov.bg/bg/proekti/sistema-za-schetovodno-otchitane/arhiv-saf-t", false, false),
        new("1.0.2", new DateOnly(2026, 4, 1), new DateOnly(2026, 10, 31),
            "Заповед № З-ЦУ-30-359/27.02.2026 (подаване по версия 1.0.2 считано от 01.04.2026); заменена от 01.11.2026 с " + Order1797,
            "https://nra.web.egov.bg/bg/documents/5280", true, false),
        new("1.0.3", new DateOnly(2026, 11, 1), null, Order1797 + ", Приложение № 1 (SAFT_BG_Schema_V_1.0.3) и № 2 (Structure Definition 1.0.3)",
            "https://nra.web.egov.bg/bg/documents/5269", true, true),
    ];

    /// <summary>The version a file submitted on this date must meet.</summary>
    public static SaftSchemaVersion For(DateOnly submissionDate) =>
        All.Single(v => (v.ValidFrom is null || submissionDate >= v.ValidFrom) && (v.ValidTo is null || submissionDate <= v.ValidTo));

    /// <summary>Приложение № 3 (Format Reporting) stays at 1.0.1: order 1797 does not change it.</summary>
    public const string FormatReportingVersion = "1.0.1";
}

public static class NapSchemaStore
{
    /// <summary>
    /// SHA-256 of the built-in copy. It is byte-identical to BG_SAFT_Schema_V_1.0.3.xsd in NAP's official
    /// SAFT_BG_Schema_V_1.0.3.rar (Приложение № 1 to order З-ЦУ-30-1797/13.10.2026, in force from 01.11.2026), downloaded
    /// 19.12.2026 from https://nra.web.egov.bg/bg/documents/5269; see docs/saft/official/README.md. NAP's file itself still
    /// declares version="1.0.2" on its root element.
    /// </summary>
    public const string BuiltInSha256 = "a152c5d02f359d7d1c132121d82db63492eed23cf0475b85f27069a2074d188f";

    /// <summary>Version by content, not by file name or the root attribute, which can disagree.</summary>
    public static string ContentVersion(byte[] xsd)
    {
        var doc = XDocument.Load(new MemoryStream(xsd));
        XNamespace xs = "http://www.w3.org/2001/XMLSchema";
        var names = doc.Descendants(xs + "element").Select(e => (string?)e.Attribute("name")).ToHashSet();
        if (names.Contains("NonDepreciableAssetDetails")) return "1.0.3";
        return (string?)doc.Root?.Attribute("version") ?? "?";
    }

    public const string OfficialPage = SaftSchemaVersions.NraPage;

    /// <summary>Folder for files the user loaded; defaults next to the database.</summary>
    public static string Folder { get; set; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AccAI", "nap");

    private static string UserSchemaPath => System.IO.Path.Combine(Folder, "BG_SAFT_Schema.xsd");

    public static bool HasUserSchema => File.Exists(UserSchemaPath);

    /// <summary>Checks that a file is NAP's SAF-T schema and keeps a copy of it. Returns problems, or none.</summary>
    public static List<string> Install(string sourcePath)
    {
        var errors = new List<string>();
        byte[] bytes;
        try { bytes = File.ReadAllBytes(sourcePath); }
        catch (Exception ex) { return new List<string> { $"Файлът не може да се прочете: {ex.Message}" }; }

        try
        {
            var root = XDocument.Load(new MemoryStream(bytes)).Root;
            if (root?.Name.LocalName != "schema" || (string?)root.Attribute("targetNamespace") != SaftExporter.Ns)
                errors.Add("Файлът не е XSD схемата на НАП за SAF-T (очаква се пространство от имена mf:nra:dgti:dxxxx:declaration:v1).");
            else if (root.Elements().All(e => (string?)e.Attribute("name") != "AuditFile"))
                errors.Add("В схемата липсва основният елемент AuditFile.");
            else
            {
                var set = new XmlSchemaSet();
                set.Add(SaftExporter.Ns, XmlReader.Create(new MemoryStream(bytes)));
                set.Compile();
            }
        }
        catch (Exception ex) { errors.Add($"Схемата не може да се зареди: {ex.Message}"); }
        if (errors.Count > 0) return errors;

        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(UserSchemaPath, bytes);
        return errors;
    }

    public static void RemoveUserSchema()
    {
        if (File.Exists(UserSchemaPath)) File.Delete(UserSchemaPath);
    }

    public static byte[] SchemaBytes()
    {
        if (HasUserSchema) return File.ReadAllBytes(UserSchemaPath);
        return BuiltInBytes();
    }

    public static SchemaInfo Info()
    {
        var bytes = SchemaBytes();
        var declared = (string?)XDocument.Load(new MemoryStream(bytes)).Root?.Attribute("version") ?? "?";
        var version = ContentVersion(bytes);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return HasUserSchema
            ? new SchemaInfo(true, version, sha, UserSchemaPath, File.GetLastWriteTime(UserSchemaPath), declared, sha == BuiltInSha256)
            : new SchemaInfo(false, version, sha, null, null, declared, sha == BuiltInSha256);
    }

    /// <summary>
    /// The schema of one version: the official file the user loaded if its content is that version, otherwise the built-in
    /// copy if it is that version. Null when AccAI has no file for it: nothing is guessed.
    /// </summary>
    public static byte[]? SchemaBytes(string version)
    {
        if (HasUserSchema)
        {
            var user = File.ReadAllBytes(UserSchemaPath);
            if (ContentVersion(user) == version) return user;
        }
        var builtIn = BuiltInBytes();
        return ContentVersion(builtIn) == version ? builtIn : null;
    }

    private static byte[] BuiltInBytes()
    {
        using var s = typeof(NapSchemaStore).Assembly.GetManifestResourceStream("BG_SAFT_Schema.xsd")!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static XmlSchemaSet? SchemaSet(string version)
    {
        var bytes = SchemaBytes(version);
        if (bytes is null) return null;
        var set = new XmlSchemaSet();
        set.Add(SaftExporter.Ns, XmlReader.Create(new MemoryStream(bytes)));
        return set;
    }
}
