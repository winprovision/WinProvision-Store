using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Packages;

namespace WinProvision.Orchestration;

public sealed class StuckUpgradeEntry
{
    public string ProviderId { get; set; } = "";

    public string PackageId { get; set; } = "";

    public string InstalledVersion { get; set; } = "";

    public string TargetVersion { get; set; } = "";

    public int Attempts { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}

[JsonSerializable(typeof(List<StuckUpgradeEntry>))]
internal sealed partial class StuckUpgradeJsonContext : JsonSerializerContext;

/// <summary>
/// Detecta loops de atualização: quando um pacote conclui upgrade com sucesso repetidas vezes
/// para a mesma versão alvo sem avançar a versão instalada, ele passa a ser suprimido das
/// listagens padrão até que a versão mude ou seja limpo manualmente.
/// </summary>
public sealed class StuckUpgradeStore
{
    public const int DefaultThreshold = 3;

    public const int MaximumEntries = 200;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly Func<string, int> _threshold;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private readonly List<StuckUpgradeEntry> _entries;

    public StuckUpgradeStore(string path, int threshold = DefaultThreshold, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, 1);

        _path = path;
        _threshold = _ => threshold;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _entries = Load();
    }

    /// <param name="path">Arquivo das tentativas.</param>
    /// <param name="threshold">Limite de tentativas do provedor, lido a cada consulta; valores abaixo de 1 usam o padrão.</param>
    /// <param name="clock">Relógio dos testes.</param>
    public StuckUpgradeStore(string path, Func<string, int> threshold, Func<DateTimeOffset>? clock = null)
        : this(path, DefaultThreshold, clock)
    {
        ArgumentNullException.ThrowIfNull(threshold);
        _threshold = provider => threshold(provider) is >= 1 and var limit ? limit : DefaultThreshold;
    }

    public event Action? Changed;

    public IReadOnlyList<StuckUpgradeEntry> Suppressed
    {
        get
        {
            lock (_gate)
            {
                return _entries
                    .Where(entry => entry.Attempts >= _threshold(entry.ProviderId))
                    .Select(Clone)
                    .ToList();
            }
        }
    }

    public void RecordUpgradeSuccess(PackageIdentity identity, string? installedVersion, string? targetVersion)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (!TryNormalizePair(installedVersion, targetVersion, out var installed, out var target))
            return;

        lock (_gate)
        {
            var existing = _entries.FirstOrDefault(entry => MatchesEntry(entry, identity, installed, target));
            if (existing is not null)
            {
                if (existing.Attempts < _threshold(existing.ProviderId))
                    existing.Attempts++;
                existing.RecordedAt = _clock();
            }
            else
            {
                _entries.RemoveAll(entry => MatchesPackage(entry, identity));
                _entries.Add(new StuckUpgradeEntry
                {
                    ProviderId = identity.ProviderId,
                    PackageId = identity.PackageId,
                    InstalledVersion = installed,
                    TargetVersion = target,
                    Attempts = 1,
                    RecordedAt = _clock(),
                });
            }

            TrimToMax(_entries);
            Save();
        }

        Changed?.Invoke();
    }

    public bool IsSuppressed(PackageIdentity identity, string? installedVersion, string? targetVersion)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (!TryNormalizePair(installedVersion, targetVersion, out var installed, out var target))
            return false;

        var limit = _threshold(identity.ProviderId);
        lock (_gate)
        {
            return _entries.Any(entry =>
                entry.Attempts >= limit
                && MatchesEntry(entry, identity, installed, target));
        }
    }

    public void Clear(PackageIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        lock (_gate)
        {
            if (_entries.RemoveAll(entry => MatchesPackage(entry, identity)) == 0)
                return;
            Save();
        }

        Changed?.Invoke();
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            if (_entries.Count == 0)
                return;
            _entries.Clear();
            Save();
        }

        Changed?.Invoke();
    }

    private static bool TryNormalizePair(
        string? installedVersion,
        string? targetVersion,
        out string installed,
        out string target)
    {
        installed = installedVersion?.Trim() ?? string.Empty;
        target = targetVersion?.Trim() ?? string.Empty;

        if (installed.Length == 0 || target.Length == 0)
            return false;

        if (installed.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || target.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            return false;

        return !installed.Equals(target, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesPackage(StuckUpgradeEntry entry, PackageIdentity identity) =>
        entry.ProviderId.Equals(identity.ProviderId, StringComparison.OrdinalIgnoreCase)
        && entry.PackageId.Equals(identity.PackageId, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesEntry(
        StuckUpgradeEntry entry,
        PackageIdentity identity,
        string installedVersion,
        string targetVersion) =>
        MatchesPackage(entry, identity)
        && entry.InstalledVersion.Equals(installedVersion, StringComparison.OrdinalIgnoreCase)
        && entry.TargetVersion.Equals(targetVersion, StringComparison.OrdinalIgnoreCase);

    private static StuckUpgradeEntry Clone(StuckUpgradeEntry entry) => new()
    {
        ProviderId = entry.ProviderId,
        PackageId = entry.PackageId,
        InstalledVersion = entry.InstalledVersion,
        TargetVersion = entry.TargetVersion,
        Attempts = entry.Attempts,
        RecordedAt = entry.RecordedAt,
    };

    private static void TrimToMax(List<StuckUpgradeEntry> entries)
    {
        if (entries.Count <= MaximumEntries)
            return;

        entries.Sort(static (left, right) => left.RecordedAt.CompareTo(right.RecordedAt));
        entries.RemoveRange(0, entries.Count - MaximumEntries);
    }

    private List<StuckUpgradeEntry> Load()
    {
        try
        {
            if (!File.Exists(_path))
                return [];

            var entries = JsonSerializer.Deserialize(File.ReadAllText(_path), StuckUpgradeJsonContext.Default.ListStuckUpgradeEntry) ?? [];
            entries.RemoveAll(entry => entry is null
                || string.IsNullOrWhiteSpace(entry.ProviderId)
                || string.IsNullOrWhiteSpace(entry.PackageId)
                || !TryNormalizePair(entry.InstalledVersion, entry.TargetVersion, out _, out _)
                || entry.Attempts < 1);
            TrimToMax(entries);
            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Save()
    {
        var tempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(_entries, StuckUpgradeJsonContext.Default.ListStuckUpgradeEntry);
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
