namespace AccAI.Core.Nomenclatures;

/// <summary>
/// The dataset files verified and shipped as the baseline of this release, by the SHA-256 of the dataset file. A
/// baseline file is active on first start; any other file (a new version, or a baseline file that was changed) needs a
/// responsible person's approval before a calculation may use it. Update this list only together with the import
/// script output and the review of the original files (docs/NOMENCLATURES.md).
/// </summary>
public static class NomenclatureBaseline
{
    public static readonly IReadOnlyDictionary<string, string> Files = new Dictionary<string, string>
    {
        // BASELINE-START
        ["AccAI.Core.Nomenclatures.Data.kid-2025.json"] = "78c1a8ba5fcddc30aa5985714b83feeea6f3cc0cba89fe3d95679b5d2f5199fc",
        ["AccAI.Core.Nomenclatures.Data.nkpd-2011-2026-01-01.json"] = "d77ec7ddd029eb806b777a1f33b8cb8f405e0fba8cc62c246f77dd321fefef0d",
        ["AccAI.Core.Nomenclatures.Data.zbdoo-2026.json"] = "84881e22e9217906448e83742c28e27a5eb6b3a548c8aa3bf3c8893eca61fd28",        // BASELINE-END
    };

    public static bool IsBaseline(DatasetManifest m) =>
        Files.TryGetValue(m.ResourceName, out var sha) && string.Equals(sha, m.DatasetSha256, StringComparison.OrdinalIgnoreCase);
}
