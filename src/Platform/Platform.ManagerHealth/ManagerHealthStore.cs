// Armazenamento adaptado de UniGetUI ManagerHealthStore.cs
// Copyright (c) 2025 Martí Climent — MIT License. Origem: https://github.com/Devolutions/UniGetUI
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WinProvision.Contracts.Health;

namespace WinProvision.Platform.ManagerHealth;

/// <summary>
/// Histórico em JSON, compartilhado entre a interface e a CLI: cada operação relê o arquivo, para um processo não apagar
/// o que o outro gravou. Falhas de leitura ou gravação nunca interrompem uma listagem.
/// </summary>
public sealed partial class ManagerHealthStore : IManagerHealthService
{
    private const int MaxRecentDurations = 10;
    private const int MaxReasonLength = 300;

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();

    public ManagerHealthStore(string path, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _clock = clock ?? TimeProvider.System;
    }

    public event Action<string>? Changed;

    public ManagerHealthReport Evaluate(string providerId, bool enabled = true, bool? found = null)
    {
        ManagerHealthRecord record;
        lock (_gate)
            record = Load().GetValueOrDefault(providerId) ?? new ManagerHealthRecord();

        return ManagerHealthEvaluator.Evaluate(providerId, record, _clock.GetUtcNow(), enabled, found,
            expectsInstalledPackages: providerId.Equals("winget", StringComparison.OrdinalIgnoreCase));
    }

    public void RecordListing(
        string providerId, ManagerListingKind kind, TimeSpan duration, int packageCount, string? failureReason, bool timedOut)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        lock (_gate)
        {
            var records = Load();
            var record = records.GetValueOrDefault(providerId) ?? new ManagerHealthRecord();
            var listing = record[kind];
            var now = _clock.GetUtcNow();
            var durations = listing.RecentDurationsMs.Append((long)duration.TotalMilliseconds)
                .TakeLast(MaxRecentDurations).ToArray();

            listing = failureReason is null
                ? listing with
                {
                    LastSuccess = now,
                    ConsecutiveFailures = 0,
                    FailureStreakStart = null,
                    LastPackageCount = packageCount,
                    RecentDurationsMs = durations,
                }
                : listing with
                {
                    LastFailure = now,
                    LastFailureReason = Clean(failureReason),
                    LastFailureWasTimeout = timedOut,
                    ConsecutiveFailures = listing.ConsecutiveFailures + 1,
                    FailureStreakStart = listing.ConsecutiveFailures == 0 ? now : listing.FailureStreakStart ?? now,
                    RecentDurationsMs = durations,
                };

            records[providerId] = kind switch
            {
                ManagerListingKind.Search => record with { Search = listing },
                ManagerListingKind.Installed => record with { Installed = listing },
                _ => record with { Updates = listing },
            };
            Save(records);
        }

        Changed?.Invoke(providerId);
    }

    private static string Clean(string reason)
    {
        var line = string.Join(' ', reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        line = UrlCredentials().Replace(line, "****@");
        return line.Length <= MaxReasonLength ? line : line[..(MaxReasonLength - 1)] + "…";
    }

    [GeneratedRegex(@"(?<=://)[^/?#\s@]+@")]
    private static partial Regex UrlCredentials();

    private Dictionary<string, ManagerHealthRecord> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize(
                    File.ReadAllBytes(_path), ManagerHealthJsonContext.Default.DictionaryStringManagerHealthRecord);
                if (loaded is not null)
                    return new(loaded, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Histórico ilegível vale como vazio; a próxima gravação o refaz.
        }

        return new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save(Dictionary<string, ManagerHealthRecord> records)
    {
        var temporary = $"{_path}.{Environment.ProcessId}.tmp";
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            File.WriteAllBytes(temporary,
                JsonSerializer.SerializeToUtf8Bytes(records, ManagerHealthJsonContext.Default.DictionaryStringManagerHealthRecord));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Perder um registro de diagnóstico é melhor que falhar a listagem.
        }
    }

    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(Dictionary<string, ManagerHealthRecord>))]
    private sealed partial class ManagerHealthJsonContext : JsonSerializerContext;
}
