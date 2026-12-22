using System.Security.Cryptography;

namespace WinProvision.Platform.CloudSync;

public static class SyncHashing
{
    /// <summary>SHA-256 em streaming: imagens grandes não vão inteiras para a memória.</summary>
    public static async Task<string> FileSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    public static string Sha256(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));
}

public sealed record SyncDiff(
    IReadOnlyList<string> Added, IReadOnlyList<string> Modified, IReadOnlyList<string> Deleted, IReadOnlyList<string> Unchanged)
{
    public bool IsEmpty => Added.Count == 0 && Modified.Count == 0 && Deleted.Count == 0;

    /// <summary>O que mudou em <paramref name="local"/> em relação a <paramref name="remote"/>.</summary>
    public static SyncDiff Compare(
        IReadOnlyDictionary<string, SyncFileEntry> local, IReadOnlyDictionary<string, SyncFileEntry> remote)
    {
        List<string> added = [], modified = [], unchanged = [];
        foreach (var (path, entry) in local.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!remote.TryGetValue(path, out var other))
                added.Add(path);
            else if (string.Equals(entry.Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase))
                unchanged.Add(path);
            else
                modified.Add(path);
        }

        return new(added, modified, [.. remote.Keys.Where(k => !local.ContainsKey(k)).Order(StringComparer.Ordinal)], unchanged);
    }
}
