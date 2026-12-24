using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Contexto JSON source-generated para o catálogo v3 (compatível com NativeAOT, sem reflexão dinâmica).
/// Campos desconhecidos são ignorados para tolerar adições retrocompatíveis no mesmo schema.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    AllowTrailingCommas = false,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(CatalogRoot))]
[JsonSerializable(typeof(CatalogSearchEntry))]
[JsonSerializable(typeof(List<CatalogSearchEntry>))]
[JsonSerializable(typeof(CatalogProduct))]
[JsonSerializable(typeof(CatalogVersion))]
public sealed partial class CatalogJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    AllowTrailingCommas = false,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(CatalogSequenceState))]
internal sealed partial class CatalogSequenceJsonContext : JsonSerializerContext
{
}
