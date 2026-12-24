namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

public sealed class CatalogClientOptions
{
    public static readonly Uri DefaultBaseUrl = new("https://cdn.winprovisionstore.com.br/v3/winget/");

    public const long DefaultMaxRootBytes = 256 * 1024;
    public const long DefaultMaxSignatureBytes = 16 * 1024;
    public const long DefaultMaxSearchCompressedBytes = 16 * 1024 * 1024;
    public const long DefaultMaxSearchDecompressedBytes = 64 * 1024 * 1024;
    public const long DefaultMaxProductBytes = 2 * 1024 * 1024;
    public const long DefaultMaxVersionBytes = 2 * 1024 * 1024;

    public Uri BaseUrl { get; init; } = DefaultBaseUrl;

    public string CacheDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinProvision",
        "CatalogV3");

    public long MaxCacheBytes { get; init; } = CatalogDiskCache.DefaultMaxBytes;

    public long MaxCacheEntryBytes { get; init; } = CatalogDiskCache.DefaultMaxEntryBytes;

    public long MaxRootBytes { get; init; } = DefaultMaxRootBytes;

    public long MaxSignatureBytes { get; init; } = DefaultMaxSignatureBytes;

    public long MaxSearchCompressedBytes { get; init; } = DefaultMaxSearchCompressedBytes;

    public long MaxSearchDecompressedBytes { get; init; } = DefaultMaxSearchDecompressedBytes;

    public long MaxProductBytes { get; init; } = DefaultMaxProductBytes;

    public long MaxVersionBytes { get; init; } = DefaultMaxVersionBytes;

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    internal string? TestPublicKeyPem { get; init; }

    internal bool AllowLoopbackHttpForTesting { get; init; }

#if DEBUG
    /// <summary>
    /// Override exclusivo de desenvolvimento (build DEBUG) para testes locais ponta a ponta (BLOCO-414).
    /// Nunca existe em builds Release.
    /// </summary>
    public string? DevelopmentPublicKeyPem { get; init; }

    /// <summary>
    /// Permite <c>http://</c> apenas em loopback (<c>localhost</c>, <c>127.0.0.1</c>, <c>[::1]</c>) em build DEBUG.
    /// Nunca existe em builds Release.
    /// </summary>
    public bool AllowDevelopmentLoopbackHttp { get; init; }
#endif

    internal string ResolvePublicKeyPem()
    {
        if (!string.IsNullOrWhiteSpace(TestPublicKeyPem))
            return TestPublicKeyPem;

#if DEBUG
        if (!string.IsNullOrWhiteSpace(DevelopmentPublicKeyPem))
            return DevelopmentPublicKeyPem;
#endif

        return CatalogSignatureVerifier.ProductionPublicKeyPem;
    }

#if !DEBUG
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Acessa flags de desenvolvimento apenas em builds DEBUG.")]
#endif
    internal bool ResolveAllowLoopbackHttp()
    {
#if DEBUG
        return AllowLoopbackHttpForTesting || AllowDevelopmentLoopbackHttp;
#else
        return false;
#endif
    }
}
