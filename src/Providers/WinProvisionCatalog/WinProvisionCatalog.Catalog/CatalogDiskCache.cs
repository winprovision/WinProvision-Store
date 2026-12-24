using System.Security.Cryptography;
using System.Text;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Cache em disco limitado para artefatos já verificados do catálogo v3 (<c>root.json</c>, <c>root.json.sig</c>,
/// <c>search</c>, produtos e versões). Usa nomes derivados do SHA-256 da chave, escrita atômica e remoção LRU.
/// </summary>
public sealed class CatalogDiskCache
{
    public const long DefaultMaxBytes = 64L * 1024 * 1024;
    public const long DefaultMaxEntryBytes = 16L * 1024 * 1024;
    public const int MaxCacheKeyLength = 512;

    private const string EntryExtension = ".cache";
    private const string PartPrefix = ".part-";

    private readonly string _root;
    private readonly long _maxBytes;
    private readonly long _maxEntryBytes;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _totalBytes;

    private sealed record Entry(long Size, DateTimeOffset LastUsed);

    public CatalogDiskCache(
        string root,
        long maxBytes = DefaultMaxBytes,
        long maxEntryBytes = DefaultMaxEntryBytes,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntryBytes);
        if (maxEntryBytes > maxBytes)
            throw new ArgumentOutOfRangeException(nameof(maxEntryBytes), "O limite por entrada não pode exceder o limite total.");

        _root = Path.GetFullPath(root);
        _maxBytes = maxBytes;
        _maxEntryBytes = maxEntryBytes;
        _clock = clock ?? TimeProvider.System;
        Directory.CreateDirectory(_root);

        lock (_gate)
        {
            foreach (var file in Directory.EnumerateFiles(_root))
            {
                var info = new FileInfo(file);
                if (info.Name.StartsWith(PartPrefix, StringComparison.Ordinal))
                {
                    TryDeleteFile(file);
                    continue;
                }

                if (info.Name.EndsWith(EntryExtension, StringComparison.Ordinal))
                {
                    _entries[info.Name] = new Entry(info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
                    _totalBytes += info.Length;
                }
            }

            EvictUntilFitsLocked(incoming: 0);
        }
    }

    public long TotalBytes
    {
        get { lock (_gate) return _totalBytes; }
    }

    public long MaxBytes => _maxBytes;

    public long MaxEntryBytes => _maxEntryBytes;

    public int EntryCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    public bool Contains(string cacheKey)
    {
        if (!IsValidKey(cacheKey))
            return false;

        var name = EntryName(cacheKey);
        lock (_gate)
            return _entries.ContainsKey(name) && File.Exists(Path.Combine(_root, name));
    }

    public byte[]? TryGetBytes(string cacheKey)
    {
        if (!IsValidKey(cacheKey))
            return null;

        var name = EntryName(cacheKey);
        lock (_gate)
        {
            if (!_entries.TryGetValue(name, out var entry))
                return null;

            var path = Path.Combine(_root, name);
            try
            {
                var bytes = File.ReadAllBytes(path);
                var now = _clock.GetUtcNow();
                File.SetLastWriteTimeUtc(path, now.UtcDateTime);
                _entries[name] = entry with { LastUsed = now };
                return bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RemoveEntryLocked(name);
                return null;
            }
        }
    }

    public bool TryStore(string cacheKey, ReadOnlySpan<byte> data)
    {
        if (!IsValidKey(cacheKey) || data.Length > _maxEntryBytes)
            return false;

        var name = EntryName(cacheKey);
        var partPath = Path.Combine(_root, PartPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(
                       partPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       81920,
                       FileOptions.SequentialScan))
            {
                stream.Write(data);
                stream.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(partPath);
            return false;
        }

        lock (_gate)
        {
            var finalPath = Path.Combine(_root, name);
            RemoveEntryLocked(name);
            EvictUntilFitsLocked(data.Length);

            if (_totalBytes + data.Length > _maxBytes)
            {
                TryDeleteFile(partPath);
                return false;
            }

            try
            {
                File.Move(partPath, finalPath, overwrite: true);
                var now = _clock.GetUtcNow();
                File.SetLastWriteTimeUtc(finalPath, now.UtcDateTime);
                _entries[name] = new Entry(data.Length, now);
                _totalBytes += data.Length;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDeleteFile(partPath);
                return false;
            }
        }
    }

    public void Remove(string cacheKey)
    {
        if (!IsValidKey(cacheKey))
            return;

        lock (_gate)
            RemoveEntryLocked(EntryName(cacheKey));
    }

    public long Clear()
    {
        lock (_gate)
        {
            var before = _totalBytes;
            foreach (var name in _entries.Keys.ToArray())
                RemoveEntryLocked(name);

            return before - _totalBytes;
        }
    }

    private void EvictUntilFitsLocked(long incoming)
    {
        if (_totalBytes + incoming <= _maxBytes)
            return;

        var victims = _entries
            .OrderBy(pair => pair.Value.LastUsed)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var victim in victims)
        {
            if (_totalBytes + incoming <= _maxBytes)
                break;

            RemoveEntryLocked(victim);
        }
    }

    private void RemoveEntryLocked(string name)
    {
        if (!_entries.TryGetValue(name, out var entry))
            return;

        var path = Path.Combine(_root, name);
        if (File.Exists(path) && !TryDeleteFile(path))
            return;

        _entries.Remove(name);
        _totalBytes -= entry.Size;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsValidKey(string? cacheKey) =>
        !string.IsNullOrWhiteSpace(cacheKey) && cacheKey.Length <= MaxCacheKeyLength;

    private static string EntryName(string cacheKey) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey))) + EntryExtension;
}
