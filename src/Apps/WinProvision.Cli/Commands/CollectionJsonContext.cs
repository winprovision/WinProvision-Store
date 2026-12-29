using System.Text.Json.Serialization;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Cli.Commands;

/// <summary>Estado interno de retomada gravado em <c>resume-state.json</c> (não altera o contrato de <c>result.json</c>).</summary>
internal sealed record CollectionResumeState
{
    public string CollectionHash { get; set; } = string.Empty;

    public DateTimeOffset StartedAt { get; set; }

    public IReadOnlyList<AppCollectionResultItem> Items { get; set; } = [];
}

/// <summary>Contexto JSON gerado em tempo de compilação (NativeAOT) para <c>collection apply</c>.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppCollectionResult))]
[JsonSerializable(typeof(AppCollectionResultItem))]
[JsonSerializable(typeof(CollectionResumeState))]
internal sealed partial class CollectionJsonContext : JsonSerializerContext;
