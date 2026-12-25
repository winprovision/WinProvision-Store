using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Platform.Leftovers;

/// <param name="Key">Provedor e id do pacote.</param>
/// <param name="Uninstalled">Falso enquanto a desinstalação não terminou: o aplicativo pode ter fechado no meio dela.</param>
/// <param name="AfterReboot">Só pode ser oferecida depois do próximo boot.</param>
/// <param name="BootedAt">Instante do boot em que foi gravada (UTC).</param>
public sealed record PendingLeftover(
    string Key, LeftoverSnapshot Snapshot, bool Uninstalled, bool AfterReboot, DateTimeOffset BootedAt, DateTimeOffset SavedAt);

[JsonSourceGenerationOptions(UseStringEnumConverter = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(List<PendingLeftover>))]
internal sealed partial class PendingLeftoverJsonContext : JsonSerializerContext;

/// <summary>
/// Limpezas ainda não decididas, para continuar depois de fechar o aplicativo ou reiniciar. A CLI e a interface usam o
/// mesmo arquivo, por isso ele é relido a cada uso. Falhas de disco não se propagam.
/// </summary>
public sealed class PendingLeftoverStore
{
    private const int MaxEntries = 100;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    // O instante do boot é calculado a partir do relógio; a folga absorve ajustes de hora.
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(2);

    private readonly string _path;
    private readonly Func<DateTimeOffset> _bootTime;
    private readonly Lock _gate = new();

    public PendingLeftoverStore(string path, Func<DateTimeOffset>? bootTime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _bootTime = bootTime ?? (() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    public static string KeyOf(string providerId, string packageId) => $"{providerId}/{packageId}";

    /// <summary>Grava (ou substitui) a limpeza do pacote.</summary>
    public PendingLeftover Save(string key, LeftoverSnapshot snapshot, bool uninstalled, bool afterReboot = false)
    {
        var entry = new PendingLeftover(key, snapshot, uninstalled, afterReboot, _bootTime(), DateTimeOffset.UtcNow);
        lock (_gate)
        {
            var entries = Load();
            entries.RemoveAll(item => Matches(item, key));
            entries.Add(entry);
            if (entries.Count > MaxEntries)
                entries.RemoveRange(0, entries.Count - MaxEntries);
            Write(entries);
        }

        return entry;
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            var entries = Load();
            if (entries.RemoveAll(item => Matches(item, key)) > 0)
                Write(entries);
        }
    }

    /// <summary>Depois de remover: o que falhou continua pendente, o resto está decidido.</summary>
    public void Settle(PendingLeftover entry, IReadOnlyList<LeftoverRemoval> removals)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var failed = removals.Where(removal => !removal.Removed).Select(removal => removal.Item).ToList();
        if (failed.Count == 0)
            Remove(entry.Key);
        else
            Save(entry.Key, entry.Snapshot with { Items = failed }, uninstalled: true);
    }

    /// <summary>O que já pode ser oferecido: exclui o que espera um boot que ainda não aconteceu.</summary>
    public IReadOnlyList<PendingLeftover> Due()
    {
        lock (_gate)
        {
            var boot = _bootTime();
            return [.. Load().Where(entry => !entry.AfterReboot || boot - entry.BootedAt > ClockTolerance)];
        }
    }

    private static bool Matches(PendingLeftover entry, string key) => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase);

    private List<PendingLeftover> Load()
    {
        try
        {
            if (!File.Exists(_path))
                return [];

            var entries = JsonSerializer.Deserialize(File.ReadAllText(_path), PendingLeftoverJsonContext.Default.ListPendingLeftover) ?? [];
            entries.RemoveAll(entry => entry is not { Key: not null, Snapshot: { Name: not null, Items: not null } }
                || DateTimeOffset.UtcNow - entry.SavedAt > MaxAge);
            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn($"Limpezas pendentes não lidas: {ex.Message}");
            return [];
        }
    }

    private void Write(List<PendingLeftover> entries)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, PendingLeftoverJsonContext.Default.ListPendingLeftover));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Limpezas pendentes não gravadas: {ex.Message}");
        }
    }
}
