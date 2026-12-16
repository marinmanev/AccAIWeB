using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace AccAI.Data.Updates;

/// <summary>update.json, published with each release next to the installer.</summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("installerUrl")] string InstallerUrl,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("notes")] string? Notes = null)
{
    public Version? ParsedVersion => System.Version.TryParse(Version.TrimStart('v', 'V'), out var v) ? v : null;
}

/// <summary>
/// Checks a release manifest for a newer version and downloads its installer, refusing any file whose
/// SHA-256 differs from the manifest. The installer then replaces the program; the database is untouched.
/// </summary>
public sealed class UpdateChecker(HttpClient http)
{
    public static bool IsNewer(UpdateManifest manifest, Version current) =>
        manifest.ParsedVersion is { } v && v > current;

    /// <summary>The manifest when it offers a newer version than <paramref name="current"/>, otherwise null.</summary>
    public async Task<UpdateManifest?> CheckAsync(string manifestUrl, Version current, CancellationToken ct = default)
    {
        var manifest = await http.GetFromJsonAsync<UpdateManifest>(manifestUrl, ct)
            ?? throw new InvalidDataException("Празен файл за обновяване.");
        if (!manifest.InstallerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Инсталаторът трябва да се изтегля по HTTPS.");
        return IsNewer(manifest, current) ? manifest : null;
    }

    public async Task<string> DownloadAsync(UpdateManifest manifest, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"AccAI-Setup-{manifest.Version}.exe");
        await using (var source = await http.GetStreamAsync(manifest.InstallerUrl, ct))
        await using (var target = File.Create(path))
            await source.CopyToAsync(target, ct);

        if (!HashMatches(path, manifest.Sha256))
        {
            File.Delete(path);
            throw new InvalidDataException("Изтегленият инсталатор не съвпада с контролната сума. Обновяването е спряно.");
        }
        return path;
    }

    public static bool HashMatches(string path, string expectedHex)
    {
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        return string.Equals(actual, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
