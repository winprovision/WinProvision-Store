// Enriquecimento sob demanda de metadados das colunas opcionais (origem do instalador e tamanho do download).
using System.Net.Http;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Gui.Shared.Models;

/// <summary>
/// Preenche <see cref="PackageRow.InstallerHost"/> e <see cref="PackageRow.DownloadSizeBytes"/> sob demanda,
/// com cache LRU limitado, concorrência controlada e timeout curto por requisição HEAD.
/// </summary>
public sealed class PackageMetadataEnricher
{
    public const int DefaultCacheCapacity = 256;

    private static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(5);

    private readonly int _capacity;
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, string? Host, long? SizeBytes)>> _cache =
        new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, string? Host, long? SizeBytes)> _lru = new();
    private readonly SemaphoreSlim _gate = new(2, 2);

    public PackageMetadataEnricher(int capacity = DefaultCacheCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    /// <summary>Quantidade atual de entradas armazenadas no cache LRU.</summary>
    public int CacheCount
    {
        get
        {
            lock (_cacheLock)
                return _cache.Count;
        }
    }

    /// <summary>Extrai o host de uma URL HTTP/HTTPS absoluta; devolve nulo para qualquer outro formato.</summary>
    public static string? ExtractHost(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && !string.IsNullOrEmpty(uri.Host)
            ? uri.Host
            : null;

    /// <summary>
    /// Carrega host e/ou tamanho de até <paramref name="maxBatch"/> linhas visíveis que ainda precisem dos dados pedidos.
    /// Sem nenhuma das duas colunas visíveis, retorna imediatamente sem tocar rede nem cache.
    /// </summary>
    public async Task EnrichAsync(
        IReadOnlyList<PackageRow> rows,
        bool needHost,
        bool needSize,
        Func<PackageIdentity, CancellationToken, Task<OperationResult<PackageDetails>>> getDetails,
        HttpClient? http,
        CancellationToken cancellationToken,
        int maxBatch = 60)
    {
        if ((!needHost && !needSize) || rows.Count == 0 || maxBatch <= 0)
            return;

        ArgumentNullException.ThrowIfNull(getDetails);

        var pending = new List<Task>(2);
        int processed = 0;

        foreach (var row in rows)
        {
            if (cancellationToken.IsCancellationRequested || processed >= maxBatch)
                break;

            bool needRowHost = needHost && row.InstallerHost is null;
            bool needRowSize = needSize && row.DownloadSizeBytes is null;
            if (!needRowHost && !needRowSize)
                continue;

            if (TryGetCache(row.RowKey, out var cachedHost, out var cachedSize))
            {
                if (needRowHost && cachedHost is not null)
                    row.InstallerHost = cachedHost;
                if (needRowSize && cachedSize is > 0)
                    row.DownloadSizeBytes = cachedSize;

                bool hasHost = !needHost || cachedHost is not null;
                bool hasSize = !needSize || cachedSize is not null;
                if (hasHost && hasSize)
                {
                    row.MetadataLoaded = true;
                    continue;
                }
            }

            processed++;
            try
            {
                await _gate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            pending.Add(FetchRowAsync(row, needHost, needSize, getDetails, http, cancellationToken));
        }

        if (pending.Count > 0)
            await Task.WhenAll(pending);
    }

    private async Task FetchRowAsync(
        PackageRow row,
        bool needHost,
        bool needSize,
        Func<PackageIdentity, CancellationToken, Task<OperationResult<PackageDetails>>> getDetails,
        HttpClient? http,
        CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            var details = await getDetails(row.Identity, cancellationToken);
            var installerUrl = details.Value?.InstallerUrl;
            var host = ExtractHost(installerUrl);
            if (needHost && host is not null && !cancellationToken.IsCancellationRequested)
                row.InstallerHost = host;

            long? sizeBytes = null;
            if (needSize
                && !cancellationToken.IsCancellationRequested
                && http is not null
                && Uri.TryCreate(installerUrl, UriKind.Absolute, out var uri)
                && uri.Scheme is "https" or "http")
            {
                try
                {
                    using var headCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    headCts.CancelAfter(HeadTimeout);
                    using var request = new HttpRequestMessage(HttpMethod.Head, uri);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headCts.Token);
                    if (response.IsSuccessStatusCode && response.Content.Headers.ContentLength is { } size and > 0)
                    {
                        sizeBytes = size;
                        if (!cancellationToken.IsCancellationRequested)
                            row.DownloadSizeBytes = size;
                    }
                }
                catch
                {
                    // Falhas ou timeout de HEAD não descartam o host já obtido nem propagam exceção.
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                SetCache(row.RowKey, host, sizeBytes);
                row.MetadataLoaded = true;
            }
        }
        catch
        {
            // Falhas de rede ou cancelamento são ignoradas para não interromper o lote.
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetCache(string key, out string? host, out long? sizeBytes)
    {
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(key, out var node))
            {
                host = null;
                sizeBytes = null;
                return false;
            }

            _lru.Remove(node);
            _lru.AddFirst(node);
            host = node.Value.Host;
            sizeBytes = node.Value.SizeBytes;
            return true;
        }
    }

    private void SetCache(string key, string? host, long? sizeBytes)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                var mergedHost = host ?? existing.Value.Host;
                var mergedSize = sizeBytes ?? existing.Value.SizeBytes;
                existing.Value = (key, mergedHost, mergedSize);
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            var node = _lru.AddFirst((key, host, sizeBytes));
            _cache[key] = node;

            while (_lru.Count > _capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _cache.Remove(oldest.Value.Key);
            }
        }
    }
}
