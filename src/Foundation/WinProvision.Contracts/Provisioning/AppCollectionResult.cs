using System.Text.Json.Serialization;

namespace WinProvision.Contracts.Provisioning;

/// <summary>Estados permitidos para cada item em <c>result.json</c>.</summary>
public static class AppCollectionItemStatus
{
    public const string Installed = "installed";
    public const string Skipped = "skipped";
    public const string Failed = "failed";

    public static bool IsValid(string? status) =>
        string.Equals(status, Installed, StringComparison.Ordinal)
        || string.Equals(status, Skipped, StringComparison.Ordinal)
        || string.Equals(status, Failed, StringComparison.Ordinal);
}

/// <summary>
/// Em que parte da aplicação o item está; o Office vai junto dos programas.
/// </summary>
public static class AppCollectionGroup
{
    public const string Preparation = "preparation";
    public const string Settings = "settings";
    public const string Programs = "programs";
}

/// <summary>Resultado da aplicação de um item da coleção em <c>result.json</c>.</summary>
public sealed record AppCollectionResultItem
{
    [JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = AppCollectionItemStatus.Failed;

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>Um dos <see cref="AppCollectionGroup"/>.</summary>
    [JsonPropertyName("group")]
    public string? Group { get; set; }

    /// <summary>Terminou sem falha, mas não fez tudo; o motivo está em <see cref="Message"/>.</summary>
    [JsonPropertyName("warning")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Warning { get; set; }
}

/// <summary>
/// Relatório gravado pelo módulo App em <c>C:\ProgramData\WinProvision\App\result.json</c>.
/// </summary>
public sealed record AppCollectionResult
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("startedAt")]
    public DateTimeOffset StartedAt { get; set; }

    [JsonPropertyName("finishedAt")]
    public DateTimeOffset FinishedAt { get; set; }

    [JsonPropertyName("items")]
    public IReadOnlyList<AppCollectionResultItem> Items { get; set; } = [];
}
