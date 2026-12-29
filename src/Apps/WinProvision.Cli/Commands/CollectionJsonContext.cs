using System.Text.Json.Serialization;
using WinProvision.Contracts.Provisioning;

namespace WinProvision.Cli.Commands;

/// <summary>Contexto JSON gerado em tempo de compilação (NativeAOT) para <c>collection apply</c>.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppCollectionResult))]
[JsonSerializable(typeof(AppCollectionResultItem))]
internal sealed partial class CollectionJsonContext : JsonSerializerContext;
