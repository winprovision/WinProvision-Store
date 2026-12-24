// Enriquecimento sob demanda de metadados das colunas opcionais (origem do instalador, tamanho do download e data de lançamento).
using System.Net.Http;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;

namespace WinProvision.Gui.Shared.Models;

/// <summary>
/// Preenche <see cref="PackageRow.InstallerHost"/>, <see cref="PackageRow.DownloadSizeBytes"/> e
/// <see cref="PackageRow.ReleaseDate"/> sob demanda,
/// com cache LRU limitado, concorrência controlada e timeout curto por requisição HEAD.
/// </summary>
public sealed class PackageMetadataEnricher
{
    public const int DefaultCacheCapacity = 256;

    private static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(5);

    private readonly int _capacity;
    private readonly Lock _cacheLock = new();
    /// <summary>Resposta do provedor. Valor nulo com a consulta feita quer dizer "não informa": não se pergunta de novo.</summary>
    private sealed record Metadata(string Key, string? Host, DateTimeOffset? ReleaseDate, bool SizeChecked, long? SizeBytes);

    private readonly Dictionary<string, LinkedListNode<Metadata>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<Metadata> _lru = new();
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
    /// Carrega os dados pedidos de até <paramref name="maxBatch"/> linhas que ainda precisem deles.
    /// Sem nenhuma das colunas visíveis, retorna imediatamente sem tocar rede nem cache.
    /// </summary>
    public async Task EnrichAsync(
        IReadOnlyList<PackageRow> rows,
        bool needHost,
        bool needSize,
        Func<PackageIdentity, CancellationToken, Task<OperationResult<PackageDetails>>> getDetails,
        HttpClient? http,
        CancellationToken cancellationToken,
        int maxBatch = 60,
        bool needDate = false)
    {
        if ((!needHost && !needSize && !needDate) || rows.Count == 0 || maxBatch <= 0)
            return;

        ArgumentNullException.ThrowIfNull(getDetails);

        var pending = new List<Task>(2);
        int processed = 0;

        foreach (var row in rows)
        {
            if (cancellationToken.IsCancellationRequested || processed >= maxBatch)
                break;

            var cached = TryGetCache(row.RowKey);
            if (cached is not null)
            {
                Apply(row, cached, needHost, needSize, needDate);
                if (!needSize || cached.SizeChecked)
                {
                    row.MetadataLoaded = true;
                    continue;
                }
            }
            else if (row.MetadataLoaded
                || !((needHost && row.InstallerHost is null)
                    || (needSize && row.DownloadSizeBytes is null)
                    || (needDate && row.ReleaseDate is null)))
            {
                // Já falhou nesta lista (recarregar tenta de novo) ou já tem tudo o que foi pedido.
                continue;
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

            pending.Add(FetchRowAsync(row, needHost, needSize, needDate, getDetails, http, cancellationToken));
        }

        if (pending.Count > 0)
            await Task.WhenAll(pending);
    }

    private async Task FetchRowAsync(
        PackageRow row,
        bool needHost,
        bool needSize,
        bool needDate,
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
            var metadata = new Metadata(row.RowKey, host, PackageRow.ParseReleaseDate(details.Value?.ReleaseDate), needSize, null);
            if (!cancellationToken.IsCancellationRequested)
                Apply(row, metadata, needHost, needSize: false, needDate);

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
                        metadata = metadata with { SizeBytes = size };
                }
                catch
                {
                    // Falhas ou timeout de HEAD não descartam o host já obtido nem propagam exceção.
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                Apply(row, metadata, needHost, needSize, needDate);
                if (details.Value is not null)
                    SetCache(metadata);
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

    private static void Apply(PackageRow row, Metadata metadata, bool needHost, bool needSize, bool needDate)
    {
        if (needHost)
            row.InstallerHost ??= metadata.Host;
        if (needSize)
            row.DownloadSizeBytes ??= metadata.SizeBytes;
        if (needDate)
            row.ReleaseDate ??= metadata.ReleaseDate;
    }

    private Metadata? TryGetCache(string key)
    {
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(key, out var node))
                return null;

            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value;
        }
    }

    private void SetCache(Metadata metadata)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(metadata.Key, out var existing))
            {
                existing.Value = metadata.SizeChecked || !existing.Value.SizeChecked
                    ? metadata
                    : metadata with { SizeChecked = true, SizeBytes = existing.Value.SizeBytes };
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            _cache[metadata.Key] = _lru.AddFirst(metadata);

            while (_lru.Count > _capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _cache.Remove(oldest.Value.Key);
            }
        }
    }
}
