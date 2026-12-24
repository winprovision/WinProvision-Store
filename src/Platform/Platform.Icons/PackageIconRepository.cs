// Repositório de ícones do WinProvision (índice v3 no CDN). Baixa o índice no máximo uma vez por dia e cada ícone
// só quando pedido, guardando-o no BoundedIconCache. Nenhum identificador de pacote é enviado ao servidor além do
// nome do próprio arquivo de ícone.
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace WinProvision.Platform.Icons;

public sealed class PackageIconRepository : IDisposable
{
    public static readonly Uri DefaultBaseUrl = new("https://cdn.winprovisionstore.com.br/v3/");

    private const int MaxIndexBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(5);

    private readonly BoundedIconCache _cache;
    private readonly LocalIconStore? _localIcons;
    private readonly string _indexFile;
    private readonly Uri _baseUrl;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PackageIconIndex? _index;
    private DateTime _retryAfter;

    public PackageIconRepository(
        BoundedIconCache cache,
        string indexFile,
        HttpMessageHandler? handler = null,
        Uri? baseUrl = null,
        LocalIconStore? localIcons = null)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _localIcons = localIcons;
        ArgumentException.ThrowIfNullOrWhiteSpace(indexFile);
        _indexFile = indexFile;
        _baseUrl = baseUrl ?? DefaultBaseUrl;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WinProvision-Store");
    }

    /// <summary>
    /// Caminho local do ícone do pacote; nulo quando não há ícone ou não há rede.
    /// Ordem: cache já baixado (se índice já carregado) → ícone local extraído (zero tráfego no R2) → CDN/R2.
    /// </summary>
    public async Task<string?> GetPathAsync(
        string providerId,
        string packageId,
        string? source,
        CancellationToken cancellationToken = default) =>
        await GetPathAsync(providerId, packageId, source, displayName: null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Versão com <paramref name="displayName"/> opcional para aumentar a taxa de acerto nos ícones locais extraídos.
    /// </summary>
    public async Task<string?> GetPathAsync(
        string providerId,
        string packageId,
        string? source,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        // 1. Se o índice já estiver em memória e o ícone do CDN já estiver em cache, retorna sem tocar na rede.
        if (_index is { } loaded && loaded.Find(providerId, packageId, source) is { } cachedRelative)
        {
            if (_cache.TryGetPath(cachedRelative) is { } cachedPath)
                return cachedPath;
        }

        // 2. Ícone local extraído do próprio Windows: evita ida ao R2 (nem sequer baixa o index.json).
        if (_localIcons?.TryGetPath(providerId, packageId, source, displayName) is { } localPath)
            return localPath;

        // 3. Consulta o índice remoto (atualizado no máximo 1× por dia) e baixa para o BoundedIconCache.
        var index = await LoadIndexAsync(cancellationToken).ConfigureAwait(false);
        var relative = index?.Find(providerId, packageId, source);
        if (relative is null)
            return null;

        // O nome do arquivo leva o hash do conteúdo: o que já está em cache nunca fica desatualizado.
        // Pacotes diferentes podem ter o mesmo ícone: se outro pedido o gravou durante este download, vale o dele.
        return _cache.TryGetPath(relative)
            ?? await DownloadFileAsync(relative, cancellationToken).ConfigureAwait(false)
            ?? _cache.TryGetPath(relative);
    }

    /// <summary>
    /// Caminho local de um arquivo do CDN fora do índice de pacotes (ex.: ícones do Office). O nome não leva hash,
    /// então pergunta ao CDN se ele mudou e só baixa e grava de novo nesse caso; o cache também serve quando o download falha.
    /// </summary>
    public async Task<string?> GetFileAsync(string relative, CancellationToken cancellationToken = default)
    {
        var cached = _cache.TryGetPath(relative);
        var tag = cached is null ? null : await ContentTagAsync(cached, cancellationToken).ConfigureAwait(false);
        return await DownloadFileAsync(relative, cancellationToken, tag).ConfigureAwait(false) ?? _cache.TryGetPath(relative);
    }

    /// <summary>O CDN (R2) usa o MD5 do conteúdo como ETag. Se um dia deixar de usar, a resposta volta a ser o arquivo inteiro.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5351", Justification = "Validador de cache HTTP, sem função de segurança.")]
    private static async Task<EntityTagHeaderValue?> ContentTagAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = File.OpenRead(path);
            return new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(await MD5.HashDataAsync(file, cancellationToken).ConfigureAwait(false))}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<string?> DownloadFileAsync(string relative, CancellationToken cancellationToken, EntityTagHeaderValue? cachedTag = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUrl, relative));
            if (cachedTag is not null)
                request.Headers.IfNoneMatch.Add(cachedTag);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > _cache.MaxEntryBytes)
                return null;

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var stored = await _cache.StoreAsync(relative, content, cancellationToken).ConfigureAwait(false);
            return stored.IsSuccess ? stored.Value : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }

    private async Task<PackageIconIndex?> LoadIndexAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_index is not null || DateTime.UtcNow < _retryAfter)
                return _index;

            if (!File.Exists(_indexFile) || DateTime.UtcNow - File.GetLastWriteTimeUtc(_indexFile) > RefreshInterval)
                await DownloadIndexAsync(cancellationToken).ConfigureAwait(false);

            if (File.Exists(_indexFile))
                _index = PackageIconIndex.Parse(await File.ReadAllBytesAsync(_indexFile, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Arquivo corrompido ou inacessível: descarta para baixar de novo na próxima tentativa.
            try { File.Delete(_indexFile); }
            catch (Exception delete) when (delete is IOException or UnauthorizedAccessException) { }
        }
        finally
        {
            if (_index is null && DateTime.UtcNow >= _retryAfter)
                _retryAfter = DateTime.UtcNow + RetryInterval;
            _gate.Release();
        }

        return _index;
    }

    private async Task DownloadIndexAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(new Uri(_baseUrl, "index.json"), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxIndexBytes)
                return;

            await response.Content.LoadIntoBufferAsync(MaxIndexBytes, cancellationToken).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(_indexFile)!);
            await File.WriteAllBytesAsync(_indexFile + ".tmp", bytes, cancellationToken).ConfigureAwait(false);
            File.Move(_indexFile + ".tmp", _indexFile, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            // Sem rede: segue com o índice antigo, se houver.
        }
    }
}
