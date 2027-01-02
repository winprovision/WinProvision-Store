using System.Text.Json;
using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe;

/// <summary>Contexto source-generated (NativeAOT, sem reflexão) para <c>winpe-config.json</c> e <c>winpe-manifest.json</c>.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = true)]
[JsonSerializable(typeof(WinPeAutonomousConfig))]
[JsonSerializable(typeof(WinPeManifest))]
[JsonSerializable(typeof(WinPeMediaStamp))]
[JsonSerializable(typeof(WinPeStageState))]
[JsonSerializable(typeof(WinPeFfuBackupManifest))]
[JsonSerializable(typeof(WinPeAgentLogRecord))]
[JsonSerializable(typeof(WinPeUiProfile))]
[JsonSerializable(typeof(WindowsReleaseCatalogDocument))]
[JsonSerializable(typeof(WindowsReleaseInfo))]
[JsonSerializable(typeof(WindowsReleaseCatalogCacheMeta))]
public sealed partial class WinPeConfigJsonContext : JsonSerializerContext
{
}

/// <summary>Serialização e leitura segura (sem reflexão) de <c>winpe-config.json</c> e <c>winpe-manifest.json</c>.</summary>
public static class WinPeConfigSerializer
{
    public const int MaxBytes = 1024 * 1024;

    public static string SerializeConfig(WinPeAutonomousConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(config, WinPeConfigJsonContext.Default.WinPeAutonomousConfig);
    }

    public static OperationResult<WinPeAutonomousConfig> DeserializeConfig(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid<WinPeAutonomousConfig>("O arquivo winpe-config.json excede o tamanho máximo permitido.");

        var trimmed = json.TrimStart('\uFEFF');
        try
        {
            // Valida schemaVersion antes da desserialização estrita para dar erro claro em arquivos antigos (ex.: v2).
            using (var doc = JsonDocument.Parse(trimmed))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return Invalid<WinPeAutonomousConfig>("O arquivo winpe-config.json deve conter um objeto JSON.");

                var hasSchema = false;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!prop.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
                        continue;

                    hasSchema = true;
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out var version))
                        return Invalid<WinPeAutonomousConfig>("Campo 'schemaVersion' inválido em winpe-config.json.");

                    if (version != WinPeAutonomousConfig.CurrentSchemaVersion)
                    {
                        return Invalid<WinPeAutonomousConfig>(
                            $"Versão de esquema de winpe-config.json não suportada: {version}. Este app exige schemaVersion {WinPeAutonomousConfig.CurrentSchemaVersion}; gere ou salve uma configuração nova.");
                    }

                    break;
                }

                if (!hasSchema)
                    return Invalid<WinPeAutonomousConfig>("Campo obrigatório 'schemaVersion' ausente em winpe-config.json.");
            }

            var config = JsonSerializer.Deserialize(
                trimmed,
                WinPeConfigJsonContext.Default.WinPeAutonomousConfig);
            return config is null
                ? Invalid<WinPeAutonomousConfig>("O arquivo winpe-config.json está vazio.")
                : OperationResults.Ok(config);
        }
        catch (JsonException ex)
        {
            return Invalid<WinPeAutonomousConfig>($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    public static string SerializeManifest(WinPeManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest, WinPeConfigJsonContext.Default.WinPeManifest);
    }

    public static OperationResult<WinPeManifest> DeserializeManifest(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid<WinPeManifest>("O arquivo winpe-manifest.json excede o tamanho máximo permitido.");

        try
        {
            var manifest = JsonSerializer.Deserialize(
                json.TrimStart('\uFEFF'),
                WinPeConfigJsonContext.Default.WinPeManifest);
            return manifest is null
                ? Invalid<WinPeManifest>("O arquivo winpe-manifest.json está vazio.")
                : OperationResults.Ok(manifest);
        }
        catch (JsonException ex)
        {
            return Invalid<WinPeManifest>($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    public static string SerializeMediaStamp(WinPeMediaStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        return JsonSerializer.Serialize(stamp, WinPeConfigJsonContext.Default.WinPeMediaStamp);
    }

    public static OperationResult<WinPeMediaStamp> DeserializeMediaStamp(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid<WinPeMediaStamp>("O arquivo winprovision-media-stamp.json excede o tamanho máximo permitido.");

        try
        {
            var stamp = JsonSerializer.Deserialize(
                json.TrimStart('\uFEFF'),
                WinPeConfigJsonContext.Default.WinPeMediaStamp);
            return stamp is null
                ? Invalid<WinPeMediaStamp>("O arquivo winprovision-media-stamp.json está vazio.")
                : OperationResults.Ok(stamp);
        }
        catch (JsonException ex)
        {
            return Invalid<WinPeMediaStamp>($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    public static string SerializeStageState(WinPeStageState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return JsonSerializer.Serialize(state, WinPeConfigJsonContext.Default.WinPeStageState);
    }

    public static OperationResult<WinPeStageState> DeserializeStageState(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid<WinPeStageState>("O arquivo stage-state.json excede o tamanho máximo permitido.");

        try
        {
            var state = JsonSerializer.Deserialize(
                json.TrimStart('\uFEFF'),
                WinPeConfigJsonContext.Default.WinPeStageState);
            return state is null
                ? Invalid<WinPeStageState>("O arquivo stage-state.json está vazio.")
                : OperationResults.Ok(state);
        }
        catch (JsonException ex)
        {
            return Invalid<WinPeStageState>($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    public static string SerializeFfuBackupManifest(WinPeFfuBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return JsonSerializer.Serialize(manifest, WinPeConfigJsonContext.Default.WinPeFfuBackupManifest);
    }

    public static string SerializeAgentLogRecord(WinPeAgentLogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(record, WinPeConfigJsonContext.Default.WinPeAgentLogRecord);
    }

    public static OperationResult<WinPeFfuBackupManifest> DeserializeFfuBackupManifest(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxBytes)
            return Invalid<WinPeFfuBackupManifest>("O arquivo backup-manifest.json excede o tamanho máximo permitido.");

        try
        {
            var manifest = JsonSerializer.Deserialize(
                json.TrimStart('\uFEFF'),
                WinPeConfigJsonContext.Default.WinPeFfuBackupManifest);
            return manifest is null
                ? Invalid<WinPeFfuBackupManifest>("O arquivo backup-manifest.json está vazio.")
                : OperationResults.Ok(manifest);
        }
        catch (JsonException ex)
        {
            return Invalid<WinPeFfuBackupManifest>($"JSON inválido ou com campo desconhecido em '{ex.Path}' (linha {ex.LineNumber + 1}).");
        }
    }

    private static OperationResult<T> Invalid<T>(string message) =>
        OperationResults.Fail<T>(OperationErrorCode.InvalidArgument, message);
}
