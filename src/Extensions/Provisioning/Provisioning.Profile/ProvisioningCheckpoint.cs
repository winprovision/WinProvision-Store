// Regras de retomada trazidas do WinProvision Orchestrator em WPF (MIT).
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Providers.Provisioning.Profile;

public enum CheckpointState
{
    Started = 0,
    Done = 1
}

public sealed record CheckpointItem(CheckpointState State, DateTimeOffset AtUtc);

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(Dictionary<string, CheckpointItem>))]
internal sealed partial class CheckpointJsonContext : JsonSerializerContext;

/// <summary>
/// Guarda, por perfil, os itens já instalados de uma aplicação que não terminou limpa.
/// Só instaladores entram aqui: os ajustes do Windows podem ser reaplicados sem risco.
/// </summary>
public sealed class ProvisioningCheckpointStore(string directory, TimeProvider? clock = null)
{
    /// <summary>Depois disso o registro é ignorado: o computador pode ter mudado.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public static ProvisioningCheckpointStore Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Checkpoints"));

    public ProvisioningCheckpoint Open(string profileName)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileName.ToUpperInvariant())));
        return new ProvisioningCheckpoint(Path.Combine(directory, hash[..16] + ".json"), _clock);
    }
}

/// <summary>Registro de um perfil. Falhas de disco são ignoradas: a retomada nunca impede a instalação.</summary>
public sealed class ProvisioningCheckpoint
{
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, CheckpointItem> _items;

    internal ProvisioningCheckpoint(string path, TimeProvider clock)
    {
        _path = path;
        _clock = clock;
        _items = Load(path);
    }

    public CheckpointState? StateOf(string key) =>
        _items.TryGetValue(key, out var item) && _clock.GetUtcNow() - item.AtUtc <= ProvisioningCheckpointStore.Lifetime
            ? item.State
            : null;

    public void Set(string key, CheckpointState state)
    {
        _items[key] = new CheckpointItem(state, _clock.GetUtcNow());
        Save();
    }

    public void Forget(string key)
    {
        if (_items.Remove(key))
            Save();
    }

    /// <summary>A aplicação terminou limpa: a próxima começa do zero.</summary>
    public void Clear()
    {
        _items.Clear();
        try
        {
            File.Delete(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem registro apagado, os itens expiram sozinhos.
        }
    }

    private static Dictionary<string, CheckpointItem> Load(string path)
    {
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize(File.ReadAllText(path), CheckpointJsonContext.Default.DictionaryStringCheckpointItem) is { } items)
                return items;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Registro ilegível vale como inexistente.
        }

        return [];
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Troca atômica: uma queda no meio da gravação não corrompe o registro anterior.
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_items, CheckpointJsonContext.Default.DictionaryStringCheckpointItem));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem disco, a aplicação segue sem retomada.
        }
    }
}
