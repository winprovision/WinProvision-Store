using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

public sealed record CatalogRoot
{
    [JsonPropertyName("schema")]
    public int Schema { get; init; }

    [JsonPropertyName("sequence")]
    public long Sequence { get; init; } = -1;

    [JsonPropertyName("generatedUtc")]
    public DateTimeOffset GeneratedUtc { get; init; }

    [JsonPropertyName("upstreamCommit")]
    public string UpstreamCommit { get; init; } = string.Empty;

    [JsonPropertyName("search")]
    public CatalogSearchPointer Search { get; init; } = new();

    [JsonPropertyName("packageCount")]
    public long PackageCount { get; init; } = -1;
}

public sealed record CatalogSearchPointer
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; init; } = -1;
}

public sealed record CatalogSearchEntry
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string Publisher { get; init; } = string.Empty;

    [JsonPropertyName("moniker")]
    public string? Moniker { get; init; }

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> Tags { get; init; } = [];

    [JsonPropertyName("latest")]
    public string Latest { get; init; } = string.Empty;

    [JsonPropertyName("architectures")]
    public IReadOnlyList<string> Architectures { get; init; } = [];

    [JsonPropertyName("path")]
    public string Path { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;
}

public sealed record CatalogProduct
{
    [JsonPropertyName("schema")]
    public int Schema { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;

    [JsonPropertyName("slug")]
    public string Slug { get; init; } = string.Empty;

    [JsonPropertyName("latestVersion")]
    public string LatestVersion { get; init; } = string.Empty;

    [JsonPropertyName("architectures")]
    public IReadOnlyList<string> Architectures { get; init; } = [];

    [JsonPropertyName("package")]
    public CatalogPackageMetadata Package { get; init; } = new();

    [JsonPropertyName("media")]
    public CatalogMedia Media { get; init; } = new();

    [JsonPropertyName("versions")]
    public IReadOnlyList<CatalogVersionSummary> Versions { get; init; } = [];
}

public sealed record CatalogPackageMetadata
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("publisher")]
    public string Publisher { get; init; } = string.Empty;

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("moniker")]
    public string? Moniker { get; init; }

    [JsonPropertyName("defaultLocale")]
    public string DefaultLocale { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("longDescription")]
    public string? LongDescription { get; init; }

    [JsonPropertyName("homepage")]
    public string? Homepage { get; init; }

    [JsonPropertyName("packageUrl")]
    public string? PackageUrl { get; init; }

    [JsonPropertyName("publisherUrl")]
    public string? PublisherUrl { get; init; }

    [JsonPropertyName("publisherSupportUrl")]
    public string? PublisherSupportUrl { get; init; }

    [JsonPropertyName("license")]
    public string? License { get; init; }

    [JsonPropertyName("licenseUrl")]
    public string? LicenseUrl { get; init; }

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> Tags { get; init; } = [];

    [JsonPropertyName("documentations")]
    public IReadOnlyList<JsonElement> Documentations { get; init; } = [];

    [JsonPropertyName("locales")]
    public IReadOnlyDictionary<string, CatalogLocaleMetadata> Locales { get; init; } =
        new Dictionary<string, CatalogLocaleMetadata>(StringComparer.OrdinalIgnoreCase);
}

public sealed record CatalogLocaleMetadata
{
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("longDescription")]
    public string? LongDescription { get; init; }
}

public sealed record CatalogMedia
{
    [JsonPropertyName("icon")]
    public string? Icon { get; init; }

    [JsonPropertyName("screenshots")]
    public IReadOnlyList<JsonElement> Screenshots { get; init; } = [];
}

public sealed record CatalogVersionSummary
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("architectures")]
    public IReadOnlyList<string> Architectures { get; init; } = [];

    [JsonPropertyName("releaseDate")]
    public string? ReleaseDate { get; init; }

    [JsonPropertyName("detailPath")]
    public string DetailPath { get; init; } = string.Empty;

    [JsonPropertyName("detailSha256")]
    public string DetailSha256 { get; init; } = string.Empty;
}

public sealed record CatalogVersion
{
    [JsonPropertyName("schema")]
    public int Schema { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("installers")]
    public IReadOnlyList<CatalogInstaller> Installers { get; init; } = [];
}

public sealed record CatalogInstaller
{
    [JsonPropertyName("architecture")]
    public string Architecture { get; init; } = string.Empty;

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("locale")]
    public string? Locale { get; init; }

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("nestedType")]
    public string? NestedType { get; init; }

    [JsonPropertyName("nestedFiles")]
    public IReadOnlyList<CatalogNestedFile> NestedFiles { get; init; } = [];

    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = string.Empty;

    [JsonPropertyName("install")]
    public CatalogInstallInfo Install { get; init; } = new();

    [JsonPropertyName("elevation")]
    public string Elevation { get; init; } = string.Empty;

    [JsonPropertyName("successCodes")]
    public IReadOnlyList<int> SuccessCodes { get; init; } = [];

    [JsonPropertyName("rebootCodes")]
    public IReadOnlyList<int> RebootCodes { get; init; } = [];

    [JsonPropertyName("dependencies")]
    public IReadOnlyList<CatalogDependency> Dependencies { get; init; } = [];

    [JsonPropertyName("windowsFeatures")]
    public IReadOnlyList<string> WindowsFeatures { get; init; } = [];

    [JsonPropertyName("minimumOS")]
    public string? MinimumOS { get; init; }

    [JsonPropertyName("productCode")]
    public string? ProductCode { get; init; }

    [JsonPropertyName("upgradeCode")]
    public string? UpgradeCode { get; init; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("displayVersion")]
    public string? DisplayVersion { get; init; }

    [JsonPropertyName("upgradeBehavior")]
    public string? UpgradeBehavior { get; init; }
}

public sealed record CatalogNestedFile
{
    [JsonPropertyName("relativeFilePath")]
    public string RelativeFilePath { get; init; } = string.Empty;

    [JsonPropertyName("portableCommandAlias")]
    public string? PortableCommandAlias { get; init; }
}

public sealed record CatalogInstallInfo
{
    [JsonPropertyName("installable")]
    public bool Installable { get; init; }

    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("silentArgs")]
    public string? SilentArgs { get; init; }

    [JsonPropertyName("customArgs")]
    public string? CustomArgs { get; init; }

    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;
}

public sealed record CatalogDependency
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("minVersion")]
    public string? MinVersion { get; init; }
}

public sealed record CatalogPackageVersion(
    CatalogSearchEntry SearchEntry,
    CatalogProduct Product,
    CatalogVersionSummary VersionSummary,
    CatalogVersion Version);

public sealed record CatalogCacheStatus(
    bool HasCachedRoot,
    bool IsSignatureValid,
    long? AcceptedSequence,
    long? CachedRootSequence,
    DateTimeOffset? GeneratedUtc,
    long? PackageCount,
    long CacheTotalBytes,
    int CacheEntryCount);

internal sealed record CatalogSequenceState
{
    [JsonPropertyName("sequence")]
    public long Sequence { get; init; }

    [JsonPropertyName("generatedUtc")]
    public DateTimeOffset? GeneratedUtc { get; init; }
}
