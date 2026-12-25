using System.Text.Json.Serialization;

namespace WinProvision.Cli.Output;

/// <summary>Diagnóstico estruturado do catálogo estático v3 para <c>doctor --json</c>.</summary>
public sealed record CliCatalogInfo(
    string State,
    long? Sequence,
    long? AcceptedSequence,
    long? CachedRootSequence,
    DateTimeOffset? GeneratedUtc,
    long? AgeSeconds,
    string Age,
    long? PackageCount,
    long CacheBytes,
    int CacheEntries);

/// <summary>
/// Item de saída. <c>Kind</c> diz como exibir: <c>package</c> (tabela), <c>operation</c>, <c>check</c>, <c>engine</c>, <c>source</c>, <c>tools</c>, <c>catalog</c>.
/// Campos nulos não são gravados no JSON.
/// </summary>
public sealed record CliItem(
    string Kind,
    string? Provider,
    string? Id,
    string? Name,
    string? Version,
    string? Available,
    string? Status,
    string? Detail,
    CliCatalogInfo? Catalog = null);

/// <summary>Falha de um provedor ou de uma operação, com código estável para automação.</summary>
public sealed record CliFailure(string Provider, string ErrorCode, string Message);

/// <summary>Envelope de saída de todo comando. Com <c>--json</c> é gravado como uma única linha.</summary>
public sealed record CliEnvelope(
    string Command,
    int ExitCode,
    string Status,
    string? Message,
    List<CliItem> Items,
    List<CliFailure> Failures);

/// <summary>Contexto source-generated: nenhuma reflexão na serialização (NativeAOT).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(CliEnvelope))]
[JsonSerializable(typeof(CliCatalogInfo))]
public sealed partial class CliJsonContext : JsonSerializerContext
{
}
