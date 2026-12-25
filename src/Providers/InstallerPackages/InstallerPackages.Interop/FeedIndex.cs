// Adaptado de UniGetUI.PackageEngine.Managers.Generic.InstallerFeeds.FeedIndex — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-429).
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Providers.InstallerPackages.Interop;

/// <summary>
/// O index.json de um feed web, gravado por <c>winprovision pkg-index</c> ao lado dos pacotes, no mesmo formato do UniGetUI.
/// Um feed em pasta não precisa dele: os instaladores são lidos direto.
/// </summary>
public sealed class FeedIndex
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public required int Version { get; init; }

    // Pacotes de macOS do UniGetUI: preservados como estão, nunca lidos aqui.
    [JsonPropertyName("packages")]
    public JsonElement[] Packages { get; init; } = [];

    [JsonPropertyName("windowsPackages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FeedIndexEntry[]? WindowsPackages { get; init; }
}

public sealed class FeedIndexEntry
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("version")]
    public required string Version { get; init; }

    // Relativo ao índice, com barras normais.
    [JsonPropertyName("file")]
    public required string File { get; init; }

    [JsonPropertyName("sha256")]
    public required string Sha256 { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("architectures")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Architectures { get; init; }

    [JsonPropertyName("icon")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; init; }

    [JsonPropertyName("windows")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FeedIndexWindows? Windows { get; init; }
}

public sealed class FeedIndexWindows
{
    [JsonPropertyName("installer")]
    public required string Installer { get; init; }

    [JsonPropertyName("publisher")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Publisher { get; init; }

    [JsonPropertyName("productCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductCode { get; init; }

    [JsonPropertyName("upgradeCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UpgradeCode { get; init; }

    [JsonPropertyName("uninstallKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UninstallKey { get; init; }

    [JsonPropertyName("displayName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; init; }

    [JsonPropertyName("installArguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InstallArguments { get; init; }

    [JsonPropertyName("uninstallArguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UninstallArguments { get; init; }

    [JsonPropertyName("scope")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Scope { get; init; }

    [JsonPropertyName("customArguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomArguments { get; init; }

    [JsonPropertyName("successCodes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? SuccessCodes { get; init; }

    [JsonPropertyName("rebootCodes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? RebootCodes { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(FeedIndex))]
public partial class FeedIndexJsonContext : JsonSerializerContext;
