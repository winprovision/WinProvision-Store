using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Platform.Icons;

/// <summary>
/// Repositório local de ícones extraídos do próprio Windows (normalizados em PNG 128×128).
/// Evita idas e vindas ao R2 para aplicativos já instalados e preenche lacunas do índice remoto.
/// </summary>
public sealed class LocalIconStore
{
    public const long DefaultMaxBytes = 25L * 1024 * 1024;
    public const int CurrentSchemaVersion = 1;
    public static readonly TimeSpan DefaultCollectionInterval = TimeSpan.FromDays(7);

    private readonly string _root;
    private readonly string _indexFile;
    private readonly long _maxBytes;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();

    private Dictionary<string, LocalIconEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, long> _fileSizes = new(StringComparer.OrdinalIgnoreCase);
    private long _totalBytes;
    private DateTimeOffset? _lastCollectedUtc;

    public LocalIconStore(
        string root,
        string indexFile,
        long maxBytes = DefaultMaxBytes,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(indexFile);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        _root = Path.GetFullPath(root);
        _indexFile = Path.GetFullPath(indexFile);
        _maxBytes = maxBytes;
        _clock = clock ?? TimeProvider.System;
        Directory.CreateDirectory(_root);
        LoadIndex();
    }

    public string RootDirectory => _root;

    public long MaxBytes => _maxBytes;

    public long TotalBytes
    {
        get { lock (_gate) return _totalBytes; }
    }

    public int EntryCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    public DateTimeOffset? LastCollectedUtc
    {
        get { lock (_gate) return _lastCollectedUtc; }
    }

    /// <summary>Indica se já passou o intervalo mínimo desde a última coleta periódica.</summary>
    public bool IsDue(TimeSpan? interval = null)
    {
        var effective = interval ?? DefaultCollectionInterval;
        lock (_gate)
        {
            if (_lastCollectedUtc is not { } last)
                return true;

            return _clock.GetUtcNow() - last >= effective;
        }
    }

    /// <summary>
    /// Procura um ícone local normalizado para o pacote (por chave <c>provider:id</c>, id puro ou nome exibido).
    /// Retorna <c>null</c> quando não houver ícone local ou o arquivo tiver sido removido do disco.
    /// </summary>
    public string? TryGetPath(string providerId, string packageId, string? source, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(packageId) && string.IsNullOrWhiteSpace(displayName))
            return null;

        lock (_gate)
        {
            foreach (var key in BuildLookupKeys(providerId, packageId, source, displayName))
            {
                if (_entries.TryGetValue(key, out var entry))
                {
                    var path = Path.Combine(_root, entry.File);
                    if (File.Exists(path))
                        return path;

                    _entries.Remove(key);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Armazena um PNG normalizado deduplicado pelo SHA-256 do conteúdo e associa uma ou mais chaves de busca.
    /// </summary>
    public bool StorePng(IEnumerable<string> keys, ReadOnlySpan<byte> pngBytes, int size = LocalIconNormalizer.DefaultSize)
    {
        if (pngBytes.IsEmpty)
            return false;

        var normalizedKeys = keys
            .Select(NormalizeKey)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedKeys.Length == 0)
            return false;

        var fileName = Convert.ToHexStringLower(SHA256.HashData(pngBytes)) + ".png";
        var fullPath = Path.Combine(_root, fileName);
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            if (!File.Exists(fullPath))
            {
                if (pngBytes.Length > _maxBytes)
                    return false;

                EvictIfNeededLocked(pngBytes.Length);
                if (_totalBytes + pngBytes.Length > _maxBytes)
                    return false;

                var tmp = fullPath + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, pngBytes);
                    File.Move(tmp, fullPath, overwrite: true);
                    _fileSizes[fileName] = pngBytes.Length;
                    _totalBytes += pngBytes.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    TryDelete(tmp);
                    return false;
                }
            }
            else if (!_fileSizes.ContainsKey(fileName))
            {
                var length = new FileInfo(fullPath).Length;
                _fileSizes[fileName] = length;
                _totalBytes += length;
            }

            foreach (var key in normalizedKeys)
                _entries[key] = new LocalIconEntry(fileName, size, now);

            return true;
        }
    }

    /// <summary>Registra o término de uma coleta periódica e grava o índice em disco de forma atômica.</summary>
    public void MarkCollectedAndSave()
    {
        lock (_gate)
        {
            _lastCollectedUtc = _clock.GetUtcNow();
            SaveIndexLocked();
        }
    }

    /// <summary>Grava o índice atual em disco sem alterar a data da última coleta.</summary>
    public void Save()
    {
        lock (_gate) SaveIndexLocked();
    }

    /// <summary>Remove todos os ícones locais extraídos e reseta o índice.</summary>
    public long Clear()
    {
        lock (_gate)
        {
            var before = _totalBytes;
            foreach (var file in _fileSizes.Keys.ToArray())
            {
                var path = Path.Combine(_root, file);
                if (TryDelete(path))
                    _fileSizes.Remove(file);
            }

            _entries.Clear();
            _totalBytes = _fileSizes.Values.Sum();
            _lastCollectedUtc = null;
            SaveIndexLocked();
            return before - _totalBytes;
        }
    }

    public static string NormalizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim();
        var sb = new StringBuilder(trimmed.Length);
        var lastWasDash = false;
        foreach (var ch in trimmed)
        {
            if (char.IsLetterOrDigit(ch) || ch is ':' or '.' or '_')
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        return sb.ToString().TrimEnd('-');
    }

    private static IEnumerable<string> BuildLookupKeys(string providerId, string packageId, string? source, string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(packageId))
        {
            var provider = providerId == "winget" && source == "msstore"
                ? "msstore"
                : providerId == "chocolatey"
                    ? "choco"
                    : providerId;

            if (!string.IsNullOrWhiteSpace(provider))
                yield return NormalizeKey($"{provider}:{packageId}");

            yield return NormalizeKey($"id:{packageId}");

            // Para IDs WinGet no formato Publisher.AppName, tenta também só AppName se existir correspondência.
            var dot = packageId.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0 && dot + 1 < packageId.Length)
                yield return NormalizeKey($"name:{packageId[(dot + 1)..]}");
        }

        if (!string.IsNullOrWhiteSpace(displayName))
            yield return NormalizeKey($"name:{displayName}");
    }

    private void EvictIfNeededLocked(long incomingBytes)
    {
        if (_totalBytes + incomingBytes <= _maxBytes)
            return;

        // Remove primeiro arquivos mais antigos que foram associados há mais tempo.
        var fileDates = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _entries.Values)
        {
            if (!fileDates.TryGetValue(entry.File, out var current) || entry.UpdatedUtc > current)
                fileDates[entry.File] = entry.UpdatedUtc;
        }

        var victims = _fileSizes.Keys
            .OrderBy(f => fileDates.TryGetValue(f, out var dt) ? dt : DateTimeOffset.MinValue)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var victim in victims)
        {
            if (_totalBytes + incomingBytes <= _maxBytes)
                break;

            var path = Path.Combine(_root, victim);
            if (!TryDelete(path))
                continue;

            _totalBytes -= _fileSizes[victim];
            _fileSizes.Remove(victim);

            foreach (var key in _entries.Where(kv => string.Equals(kv.Value.File, victim, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToArray())
                _entries.Remove(key);
        }
    }

    private void LoadIndex()
    {
        lock (_gate)
        {
            _entries.Clear();
            _fileSizes.Clear();
            _totalBytes = 0;

            foreach (var path in Directory.EnumerateFiles(_root))
            {
                var name = Path.GetFileName(path);
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(path);
                    continue;
                }

                if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    var len = new FileInfo(path).Length;
                    _fileSizes[name] = len;
                    _totalBytes += len;
                }
            }

            if (!File.Exists(_indexFile))
                return;

            try
            {
                var bytes = File.ReadAllBytes(_indexFile);
                var data = JsonSerializer.Deserialize(bytes, LocalIconJsonContext.Default.LocalIconIndexDocument);
                if (data is null || data.SchemaVersion != CurrentSchemaVersion)
                    return;

                _lastCollectedUtc = data.LastCollectedUtc;
                if (data.Entries is not null)
                {
                    foreach (var (key, entry) in data.Entries)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.File) && _fileSizes.ContainsKey(entry.File))
                            _entries[key] = entry;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Índice corrompido: inicia limpo e será regravado na próxima coleta.
            }
        }
    }

    private void SaveIndexLocked()
    {
        var dir = Path.GetDirectoryName(_indexFile);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var doc = new LocalIconIndexDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            LastCollectedUtc = _lastCollectedUtc,
            Entries = _entries,
        };

        var tmp = _indexFile + ".tmp";
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(doc, LocalIconJsonContext.Default.LocalIconIndexDocument);
            File.WriteAllBytes(tmp, json);
            File.Move(tmp, _indexFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
        }
    }

    private static bool TryDelete(string path)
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
}

public sealed record LocalIconEntry(string File, int Size, DateTimeOffset UpdatedUtc);

internal sealed class LocalIconIndexDocument
{
    public int SchemaVersion { get; set; } = LocalIconStore.CurrentSchemaVersion;

    public DateTimeOffset? LastCollectedUtc { get; set; }

    public Dictionary<string, LocalIconEntry>? Entries { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LocalIconIndexDocument))]
[JsonSerializable(typeof(LocalIconEntry))]
[JsonSerializable(typeof(Dictionary<string, LocalIconEntry>))]
internal sealed partial class LocalIconJsonContext : JsonSerializerContext
{
}
