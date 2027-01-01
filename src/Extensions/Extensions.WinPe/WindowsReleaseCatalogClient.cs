using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;

namespace WinProvision.Extensions.WinPe;

/// <summary>Metadados de cache HTTP do arquivo remoto <c>windows-releases.json</c>.</summary>
public sealed record WindowsReleaseCatalogCacheMeta
{
    public string? ETag { get; set; }
    public DateTimeOffset? CheckedAtUtc { get; set; }
}

/// <summary>
/// Baixa <c>data/windows-releases.json</c> do GitHub com ETag e cache em disco.
/// Trata HTTP 404 (antes do arquivo existir na <c>main</c>), erro de rede e JSON inválido silenciosamente,
/// preservando o último catálogo válido ou a cópia embutida.
/// </summary>
public sealed class WindowsReleaseCatalogClient
{
    public const string DefaultFeedUrl = "https://raw.githubusercontent.com/winprovision/WinProvision-Store/main/data/windows-releases.json";
    public const string UrlEnvironmentVariable = "WINPROVISION_WINDOWS_RELEASES_URL";
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(24);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly Uri _feedUri;
    private readonly TimeSpan _ttl;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WindowsReleaseCatalogClient(
        HttpClient? httpClient = null,
        string? cacheDirectory = null,
        Uri? feedUri = null,
        TimeSpan? ttl = null,
        TimeProvider? timeProvider = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "Cache")
            : cacheDirectory;
        _feedUri = feedUri ?? ResolveFeedUri();
        _ttl = ttl ?? DefaultTtl;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string CacheFilePath => Path.Combine(_cacheDirectory, "windows-releases.json");
    private string MetaFilePath => Path.Combine(_cacheDirectory, "windows-releases.meta.json");

    public WindowsReleaseCatalogDocument LoadCachedOrEmbedded()
    {
        var embedded = WindowsReleaseCatalog.LoadEmbedded();
        var cached = TryReadCached();
        if (cached is null)
            return embedded;

        return CompareUpdatedAt(cached.UpdatedAt, embedded.UpdatedAt) >= 0
            ? cached
            : embedded;
    }

    /// <summary>Retorna o JSON do catálogo ativo (cache válido mais recente ou cópia embutida) para gravar na mídia WinPE.</summary>
    public string GetActiveCatalogJson()
    {
        var embedded = WindowsReleaseCatalog.LoadEmbedded();
        if (TryReadCachedText() is { } text
            && WindowsReleaseCatalog.TryParseAndValidate(text) is { IsSuccess: true, Value: { } cached }
            && CompareUpdatedAt(cached.UpdatedAt, embedded.UpdatedAt) >= 0)
        {
            return text;
        }

        return WindowsReleaseCatalog.GetEmbeddedJson();
    }

    public async Task<WindowsReleaseCatalogDocument> RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = LoadCachedOrEmbedded();
            var meta = TryReadMeta();
            var now = _timeProvider.GetUtcNow();

            if (!force && meta?.CheckedAtUtc is { } checkedAt && (now - checkedAt) < _ttl)
                return current;

            using var request = new HttpRequestMessage(HttpMethod.Get, _feedUri);
            if (!string.IsNullOrWhiteSpace(meta?.ETag)
                && EntityTagHeaderValue.TryParse(meta.ETag, out var etag))
            {
                request.Headers.IfNoneMatch.Add(etag);
            }

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                TryWriteMeta(new WindowsReleaseCatalogCacheMeta { ETag = meta?.ETag, CheckedAtUtc = now });
                return current;
            }

            // Antes de data/windows-releases.json existir na main, o 404 é esperado e não deve incomodar o usuário.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                TryWriteMeta(new WindowsReleaseCatalogCacheMeta { ETag = null, CheckedAtUtc = now });
                return current;
            }

            if (!response.IsSuccessStatusCode)
                return current;

            if (response.Content.Headers.ContentLength > WindowsReleaseCatalog.MaxCatalogBytes)
                return current;

            await response.Content.LoadIntoBufferAsync(WindowsReleaseCatalog.MaxCatalogBytes, cancellationToken).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = WindowsReleaseCatalog.TryParseAndValidate(json);
            if (!parsed.IsSuccess || parsed.Value is null)
            {
                AppLog.Warn($"Catálogo remoto windows-releases.json descartado por ser inválido: {parsed.Message}");
                return current;
            }

            var embedded = WindowsReleaseCatalog.LoadEmbedded();
            if (CompareUpdatedAt(parsed.Value.UpdatedAt, embedded.UpdatedAt) < 0)
            {
                TryWriteMeta(new WindowsReleaseCatalogCacheMeta { ETag = response.Headers.ETag?.ToString(), CheckedAtUtc = now });
                return embedded;
            }

            TryWriteAtomic(CacheFilePath, json);
            TryWriteMeta(new WindowsReleaseCatalogCacheMeta
            {
                ETag = response.Headers.ETag?.ToString(),
                CheckedAtUtc = now,
            });
            return parsed.Value;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            return LoadCachedOrEmbedded();
        }
        finally
        {
            _gate.Release();
        }
    }

    private WindowsReleaseCatalogDocument? TryReadCached()
    {
        var text = TryReadCachedText();
        if (text is null)
            return null;

        var parsed = WindowsReleaseCatalog.TryParseAndValidate(text);
        return parsed.IsSuccess ? parsed.Value : null;
    }

    private string? TryReadCachedText()
    {
        try
        {
            if (!File.Exists(CacheFilePath))
                return null;
            if (new FileInfo(CacheFilePath).Length > WindowsReleaseCatalog.MaxCatalogBytes)
                return null;
            return File.ReadAllText(CacheFilePath, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private WindowsReleaseCatalogCacheMeta? TryReadMeta()
    {
        try
        {
            if (!File.Exists(MetaFilePath))
                return null;
            var json = File.ReadAllText(MetaFilePath, Utf8NoBom);
            return JsonSerializer.Deserialize(json, WinPeConfigJsonContext.Default.WindowsReleaseCatalogCacheMeta);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void TryWriteMeta(WindowsReleaseCatalogCacheMeta meta)
    {
        var json = JsonSerializer.Serialize(meta, WinPeConfigJsonContext.Default.WindowsReleaseCatalogCacheMeta);
        TryWriteAtomic(MetaFilePath, json);
    }

    private void TryWriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            File.WriteAllText(temp, content, Utf8NoBom);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static int CompareUpdatedAt(string? a, string? b)
    {
        if (DateOnly.TryParse(a, System.Globalization.CultureInfo.InvariantCulture, out var da)
            && DateOnly.TryParse(b, System.Globalization.CultureInfo.InvariantCulture, out var db))
        {
            return da.CompareTo(db);
        }

        return string.CompareOrdinal(a ?? string.Empty, b ?? string.Empty);
    }

    private static Uri ResolveFeedUri()
    {
        var env = Environment.GetEnvironmentVariable(UrlEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(env) && Uri.TryCreate(env, UriKind.Absolute, out var custom)
            && custom.Scheme is "https" or "http")
        {
            return custom;
        }

        return new Uri(DefaultFeedUrl);
    }
}
