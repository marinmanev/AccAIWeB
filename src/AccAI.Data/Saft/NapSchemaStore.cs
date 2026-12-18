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
public static class NapSchemaStore
{
    /// <summary>
    /// SHA-256 of the built-in copy. It has the content of schema 1.0.3 (NRA order З-ЦУ-30-1797/13.10.2026, in force for files
    /// from 01.11.2026): Asset/NonDepreciableAssetDetails, optional StartUpDate, repeatable InvoiceSettlement. Its root
    /// "version" attribute still says 1.0.2. This hash has NOT been compared with the file on nra.bg (not reachable from the
    /// build environment): load the official file on the SAF-T page, AccAI shows whether it matches.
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

    public const string OfficialPage =
        "https://nra.bg/wps/portal/nra/proekti/sistema-za-schetovodno-otchitane/zapoved%20na%20izpulnitelnia%20director%20za%20podavane%20na%20saf-t";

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
        using var s = typeof(NapSchemaStore).Assembly.GetManifestResourceStream("BG_SAFT_Schema.xsd")!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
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

    public static XmlSchemaSet SchemaSet()
    {
        var set = new XmlSchemaSet();
        set.Add(SaftExporter.Ns, XmlReader.Create(new MemoryStream(SchemaBytes())));
        return set;
    }
}
