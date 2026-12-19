using System.Security.Cryptography;

namespace AccAI.Data.Regulatory;

/// <summary>
/// Keeps original documents write-once, named by their SHA-256 (ab/abcdef….pdf). The same bytes are stored once;
/// an existing file is never overwritten.
/// </summary>
public sealed class RegulatoryDocumentStore(string root)
{
    public string Root { get; } = root;

    public static string Sha256(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    /// <summary>Stores the bytes and returns (hash, relative path, whether the file was already there).</summary>
    public async Task<(string Hash, string RelativePath, bool Existed)> SaveAsync(byte[] content, string extension, CancellationToken ct = default)
    {
        var hash = Sha256(content);
        var ext = new string((extension ?? "").TrimStart('.').Where(char.IsLetterOrDigit).Take(8).ToArray()).ToLowerInvariant();
        var relative = Path.Combine(hash[..2], ext.Length > 0 ? $"{hash}.{ext}" : hash);
        var full = Path.Combine(Root, relative);
        if (File.Exists(full)) return (hash, relative, true);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp, content, ct);
        try { File.Move(temp, full); }
        catch (IOException) when (File.Exists(full)) { File.Delete(temp); return (hash, relative, true); }
        File.SetAttributes(full, FileAttributes.ReadOnly);
        return (hash, relative, false);
    }

    /// <summary>Reads a stored original and checks that it still has the hash it was stored under.</summary>
    public async Task<byte[]> ReadVerifiedAsync(string relativePath, string expectedHash, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relativePath));
        if (!full.StartsWith(Path.GetFullPath(Root), StringComparison.Ordinal)) throw new InvalidOperationException("Невалиден път до документ.");
        var bytes = await File.ReadAllBytesAsync(full, ct);
        if (Sha256(bytes) != expectedHash) throw new InvalidOperationException("Архивираният документ е променен: SHA-256 не съвпада.");
        return bytes;
    }
}
