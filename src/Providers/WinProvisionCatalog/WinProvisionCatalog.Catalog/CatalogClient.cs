using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WinProvision.Providers.WinProvisionCatalog.Catalog;

/// <summary>
/// Cliente de leitura confiável do catálogo estático v3 (doc 42, BLOCO-409).
/// Valida assinatura ECDSA P-256 do <c>root.json</c>, anti-retrocesso por <c>sequence</c>,
/// SHA-256 e tamanho de cada elo, caminhos relativos seguros, limites rígidos em streaming e HTTPS.
/// </summary>
public sealed class CatalogClient : IDisposable
{
    public const int SupportedSchema = 3;

    private const string RootFileKey = "root.json";
    private const string SignatureFileKey = "root.json.sig";
    private const int StreamBufferSize = 65536;

    private readonly CatalogClientOptions _options;
    private readonly CatalogDiskCache _cache;
    private readonly CatalogSequenceStore _sequenceStore;
    private readonly HttpClient _http;
    private readonly Uri _baseUrl;
    private readonly string _publicKeyPem;
    private readonly bool _allowLoopbackHttp;

    public CatalogClient(CatalogClientOptions? options = null, HttpMessageHandler? handler = null)
    {
        _options = options ?? new CatalogClientOptions();
        ValidateOptions(_options);

        _baseUrl = EnsureTrailingSlash(_options.BaseUrl);
        _publicKeyPem = _options.ResolvePublicKeyPem();
        _allowLoopbackHttp = _options.ResolveAllowLoopbackHttp();

        _cache = new CatalogDiskCache(
            _options.CacheDirectory,
            _options.MaxCacheBytes,
            _options.MaxCacheEntryBytes,
            _options.Clock);
        _sequenceStore = new CatalogSequenceStore(_options.CacheDirectory);

        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxConnectionsPerServer = 4
            })
            : new HttpClient(handler);

        _http.Timeout = _options.RequestTimeout;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WinProvision-Next/2.0");
    }

    public CatalogCacheStatus GetCachedStatus()
    {
        var acceptedSequence = _sequenceStore.GetAcceptedSequence();
        var rootBytes = _cache.TryGetBytes(RootFileKey);
        var sigBytes = _cache.TryGetBytes(SignatureFileKey);

        long? cachedSequence = null;
        DateTimeOffset? generatedUtc = null;
        long? packageCount = null;
        var hasCachedRoot = rootBytes is not null && sigBytes is not null;
        var signatureValid = false;

        if (rootBytes is not null && sigBytes is not null)
        {
            signatureValid = CatalogSignatureVerifier.Verify(rootBytes, sigBytes, _publicKeyPem) == CatalogFailureReason.None;
            try
            {
                var root = JsonSerializer.Deserialize(rootBytes, CatalogJsonContext.Default.CatalogRoot);
                if (root is not null)
                {
                    cachedSequence = root.Sequence >= 0 ? root.Sequence : null;
                    generatedUtc = root.GeneratedUtc != default ? root.GeneratedUtc : null;
                    packageCount = root.PackageCount >= 0 ? root.PackageCount : null;
                }
            }
            catch (JsonException)
            {
                signatureValid = false;
            }
        }

        return new CatalogCacheStatus(
            HasCachedRoot: hasCachedRoot,
            IsSignatureValid: signatureValid,
            AcceptedSequence: acceptedSequence,
            CachedRootSequence: cachedSequence,
            GeneratedUtc: generatedUtc,
            PackageCount: packageCount,
            CacheTotalBytes: _cache.TotalBytes,
            CacheEntryCount: _cache.EntryCount);
    }

    public async Task<CatalogReadResult<CatalogRoot>> GetRootAsync(CancellationToken cancellationToken = default)
    {
        if (!CatalogPathValidator.IsAllowedUrl(_baseUrl, _allowLoopbackHttp))
            return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.InvalidUrl, $"URL base inválida ou não-HTTPS: '{_baseUrl}'.");

        if (!CatalogSignatureVerifier.HasValidPublicKey(_publicKeyPem))
            return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.MissingPublicKey, "Chave pública de verificação do catálogo ausente ou inválida.");

        var rootUri = new Uri(_baseUrl, RootFileKey);
        var sigUri = new Uri(_baseUrl, SignatureFileKey);

        // Publicação entre root.json e root.json.sig não é atômica: repete uma vez se a assinatura falhar.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var rootFetch = await FetchBytesBoundedAsync(rootUri, _options.MaxRootBytes, cancellationToken).ConfigureAwait(false);
            if (!rootFetch.IsSuccess)
            {
                if (IsOfflineOrTransient(rootFetch.FailureReason))
                    return TryReadRootFromCache(rootFetch.FailureReason, rootFetch.ErrorMessage);

                return CatalogReadResults.Fail<CatalogRoot>(rootFetch.FailureReason, rootFetch.ErrorMessage!);
            }

            var sigFetch = await FetchBytesBoundedAsync(sigUri, _options.MaxSignatureBytes, cancellationToken).ConfigureAwait(false);
            if (!sigFetch.IsSuccess)
            {
                if (IsOfflineOrTransient(sigFetch.FailureReason))
                    return TryReadRootFromCache(sigFetch.FailureReason, sigFetch.ErrorMessage);

                return CatalogReadResults.Fail<CatalogRoot>(sigFetch.FailureReason, sigFetch.ErrorMessage!);
            }

            var rootBytes = rootFetch.Value!;
            var sigBytes = sigFetch.Value!;

            var sigStatus = CatalogSignatureVerifier.Verify(rootBytes, sigBytes, _publicKeyPem);
            if (sigStatus == CatalogFailureReason.InvalidSignature && attempt == 0)
                continue;

            if (sigStatus != CatalogFailureReason.None)
                return CatalogReadResults.Fail<CatalogRoot>(sigStatus, "Assinatura de root.json inválida.");

            var parsed = ParseAndValidateRoot(rootBytes);
            if (!parsed.IsSuccess)
                return parsed;

            var root = parsed.Value!;
            if (!_sequenceStore.TryAccept(root.Sequence, root.GeneratedUtc))
            {
                var accepted = _sequenceStore.GetAcceptedSequence();
                return CatalogReadResults.Fail<CatalogRoot>(
                    CatalogFailureReason.SequenceRollback,
                    $"Sequence {root.Sequence} é menor que o já aceito ({accepted}).");
            }

            _cache.TryStore(RootFileKey, rootBytes);
            _cache.TryStore(SignatureFileKey, sigBytes);
            return CatalogReadResults.Ok(root, fromCache: false);
        }

        return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.InvalidSignature, "Assinatura de root.json inválida.");
    }

    public async Task<CatalogReadResult<IReadOnlyList<CatalogSearchEntry>>> GetSearchAsync(
        CatalogRoot root,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);

        if (!CatalogPathValidator.IsAllowedUrl(_baseUrl, _allowLoopbackHttp))
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.InvalidUrl, $"URL base inválida ou não-HTTPS: '{_baseUrl}'.");

        if (root.Search is null || !CatalogPathValidator.IsSafeRelativePath(root.Search.Path))
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.UnsafePath, "Caminho de search inválido ou inseguro.");

        if (!CatalogPathValidator.IsSha256Hex(root.Search.Sha256))
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.InvalidJson, "SHA-256 de search inválido no root.json.");

        if (root.Search.Size < 0)
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.InvalidJson, "Tamanho de search negativo no root.json.");

        if (root.Search.Size > _options.MaxSearchCompressedBytes)
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(
                CatalogFailureReason.ResponseTooLarge,
                $"Índice de busca ({root.Search.Size} bytes) excede o limite de {_options.MaxSearchCompressedBytes} bytes.");

        var searchUri = new Uri(_baseUrl, root.Search.Path);
        if (!CatalogPathValidator.IsAllowedUrl(searchUri, _allowLoopbackHttp))
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.InvalidUrl, $"URL de search inválida: '{searchUri}'.");

        var bytesResult = await FetchOrCacheVerifiedBytesAsync(
            root.Search.Path,
            searchUri,
            _options.MaxSearchCompressedBytes,
            root.Search.Sha256,
            root.Search.Size,
            cancellationToken).ConfigureAwait(false);

        if (!bytesResult.IsSuccess)
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(bytesResult.FailureReason, bytesResult.ErrorMessage!);

        var compressedBytes = bytesResult.Value!.Bytes;
        byte[] jsonBytes;
        if (root.Search.Path.EndsWith(".br", StringComparison.OrdinalIgnoreCase))
        {
            var decompressed = DecompressBrotliBounded(compressedBytes, _options.MaxSearchDecompressedBytes);
            if (!decompressed.IsSuccess)
                return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(decompressed.FailureReason, decompressed.ErrorMessage!);

            jsonBytes = decompressed.Value!;
        }
        else
        {
            if (compressedBytes.Length > _options.MaxSearchDecompressedBytes)
                return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(CatalogFailureReason.DecompressedTooLarge, "Índice de busca excede o limite descomprimido.");

            jsonBytes = compressedBytes;
        }

        var entriesResult = DeserializeStrict(jsonBytes, CatalogJsonContext.Default.ListCatalogSearchEntry, "search");
        if (!entriesResult.IsSuccess)
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(entriesResult.FailureReason, entriesResult.ErrorMessage!);

        var entries = entriesResult.Value!;
        var validation = ValidateSearchEntries(entries);
        if (validation != CatalogFailureReason.None)
            return CatalogReadResults.Fail<IReadOnlyList<CatalogSearchEntry>>(validation, "Entrada inválida ou caminho inseguro no índice de busca.");

        return CatalogReadResults.Ok<IReadOnlyList<CatalogSearchEntry>>(entries, bytesResult.FromCache);
    }

    public async Task<CatalogReadResult<CatalogSearchEntry>> FindSearchEntryAsync(
        string packageId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return CatalogReadResults.Fail<CatalogSearchEntry>(CatalogFailureReason.PackageNotFound, "Identificador de pacote vazio.");

        var rootResult = await GetRootAsync(cancellationToken).ConfigureAwait(false);
        if (!rootResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogSearchEntry>(rootResult.FailureReason, rootResult.ErrorMessage!);

        var searchResult = await GetSearchAsync(rootResult.Value!, cancellationToken).ConfigureAwait(false);
        if (!searchResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogSearchEntry>(searchResult.FailureReason, searchResult.ErrorMessage!);

        foreach (var entry in searchResult.Value!)
        {
            if (string.Equals(entry.Id, packageId, StringComparison.OrdinalIgnoreCase))
                return CatalogReadResults.Ok(entry, rootResult.FromCache || searchResult.FromCache);
        }

        return CatalogReadResults.Fail<CatalogSearchEntry>(
            CatalogFailureReason.PackageNotFound,
            $"Pacote '{packageId}' não encontrado no catálogo v3.");
    }

    public async Task<CatalogReadResult<CatalogProduct>> GetProductAsync(
        CatalogSearchEntry searchEntry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(searchEntry);

        if (!CatalogPathValidator.IsAllowedUrl(_baseUrl, _allowLoopbackHttp))
            return CatalogReadResults.Fail<CatalogProduct>(CatalogFailureReason.InvalidUrl, $"URL base inválida ou não-HTTPS: '{_baseUrl}'.");

        if (!CatalogPathValidator.IsSafeRelativePath(searchEntry.Path))
            return CatalogReadResults.Fail<CatalogProduct>(CatalogFailureReason.UnsafePath, $"Caminho de produto inseguro: '{searchEntry.Path}'.");

        if (!CatalogPathValidator.IsSha256Hex(searchEntry.Sha256))
            return CatalogReadResults.Fail<CatalogProduct>(CatalogFailureReason.InvalidJson, "SHA-256 do produto inválido na entrada de busca.");

        var productUri = new Uri(_baseUrl, searchEntry.Path);
        if (!CatalogPathValidator.IsAllowedUrl(productUri, _allowLoopbackHttp))
            return CatalogReadResults.Fail<CatalogProduct>(CatalogFailureReason.InvalidUrl, $"URL de produto inválida: '{productUri}'.");

        var bytesResult = await FetchOrCacheVerifiedBytesAsync(
            searchEntry.Path,
            productUri,
            _options.MaxProductBytes,
            searchEntry.Sha256,
            expectedSize: null,
            cancellationToken).ConfigureAwait(false);

        if (!bytesResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogProduct>(bytesResult.FailureReason, bytesResult.ErrorMessage!);

        var parsed = DeserializeStrict(bytesResult.Value!.Bytes, CatalogJsonContext.Default.CatalogProduct, "produto");
        if (!parsed.IsSuccess)
            return parsed;

        var product = parsed.Value!;
        var validation = ValidateProduct(product, searchEntry.Id);
        if (validation.Reason != CatalogFailureReason.None)
            return CatalogReadResults.Fail<CatalogProduct>(validation.Reason, validation.Message);

        return CatalogReadResults.Ok(product, bytesResult.FromCache);
    }

    public async Task<CatalogReadResult<CatalogVersion>> GetVersionAsync(
        CatalogSearchEntry searchEntry,
        CatalogVersionSummary versionSummary,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(searchEntry);
        ArgumentNullException.ThrowIfNull(versionSummary);

        if (!CatalogPathValidator.IsAllowedUrl(_baseUrl, _allowLoopbackHttp))
            return CatalogReadResults.Fail<CatalogVersion>(CatalogFailureReason.InvalidUrl, $"URL base inválida ou não-HTTPS: '{_baseUrl}'.");

        if (!CatalogPathValidator.TryCombineRelativePath(searchEntry.Path, versionSummary.DetailPath, out var resolvedPath))
            return CatalogReadResults.Fail<CatalogVersion>(CatalogFailureReason.UnsafePath, $"Caminho de versão inseguro: '{versionSummary.DetailPath}'.");

        if (!CatalogPathValidator.IsSha256Hex(versionSummary.DetailSha256))
            return CatalogReadResults.Fail<CatalogVersion>(CatalogFailureReason.InvalidJson, "SHA-256 da versão inválido no manifesto do produto.");

        var versionUri = new Uri(_baseUrl, resolvedPath);
        if (!CatalogPathValidator.IsAllowedUrl(versionUri, _allowLoopbackHttp))
            return CatalogReadResults.Fail<CatalogVersion>(CatalogFailureReason.InvalidUrl, $"URL de versão inválida: '{versionUri}'.");

        var bytesResult = await FetchOrCacheVerifiedBytesAsync(
            resolvedPath,
            versionUri,
            _options.MaxVersionBytes,
            versionSummary.DetailSha256,
            expectedSize: null,
            cancellationToken).ConfigureAwait(false);

        if (!bytesResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogVersion>(bytesResult.FailureReason, bytesResult.ErrorMessage!);

        var parsed = DeserializeStrict(bytesResult.Value!.Bytes, CatalogJsonContext.Default.CatalogVersion, "versão");
        if (!parsed.IsSuccess)
            return parsed;

        var version = parsed.Value!;
        var validation = ValidateVersion(version, _allowLoopbackHttp);
        if (validation.Reason != CatalogFailureReason.None)
            return CatalogReadResults.Fail<CatalogVersion>(validation.Reason, validation.Message);

        return CatalogReadResults.Ok(version, bytesResult.FromCache);
    }

    public async Task<CatalogReadResult<CatalogPackageVersion>> GetPackageWithVersionAsync(
        string packageId,
        string? requestedVersion = null,
        CancellationToken cancellationToken = default)
    {
        var entryResult = await FindSearchEntryAsync(packageId, cancellationToken).ConfigureAwait(false);
        if (!entryResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogPackageVersion>(entryResult.FailureReason, entryResult.ErrorMessage!);

        var entry = entryResult.Value!;
        var productResult = await GetProductAsync(entry, cancellationToken).ConfigureAwait(false);
        if (!productResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogPackageVersion>(productResult.FailureReason, productResult.ErrorMessage!);

        var product = productResult.Value!;
        var summary = SelectVersionSummary(product, requestedVersion);
        if (summary is null)
        {
            return CatalogReadResults.Fail<CatalogPackageVersion>(
                CatalogFailureReason.PackageNotFound,
                $"Versão '{requestedVersion}' do pacote '{product.Id}' não encontrada no catálogo v3.");
        }

        var versionResult = await GetVersionAsync(entry, summary, cancellationToken).ConfigureAwait(false);
        if (!versionResult.IsSuccess)
            return CatalogReadResults.Fail<CatalogPackageVersion>(versionResult.FailureReason, versionResult.ErrorMessage!);

        var combinedFromCache = entryResult.FromCache || productResult.FromCache || versionResult.FromCache;
        return CatalogReadResults.Ok(
            new CatalogPackageVersion(entry, product, summary, versionResult.Value!),
            combinedFromCache);
    }

    public void Dispose() => _http.Dispose();

    private CatalogReadResult<CatalogRoot> TryReadRootFromCache(CatalogFailureReason networkReason, string? networkError)
    {
        var cachedRoot = _cache.TryGetBytes(RootFileKey);
        var cachedSig = _cache.TryGetBytes(SignatureFileKey);
        if (cachedRoot is null || cachedSig is null)
        {
            var reason = networkReason == CatalogFailureReason.Offline
                ? CatalogFailureReason.Offline
                : CatalogFailureReason.Offline;
            return CatalogReadResults.Fail<CatalogRoot>(reason, networkError ?? "Catálogo offline e sem root em cache.");
        }

        var sigStatus = CatalogSignatureVerifier.Verify(cachedRoot, cachedSig, _publicKeyPem);
        if (sigStatus != CatalogFailureReason.None)
            return CatalogReadResults.Fail<CatalogRoot>(sigStatus, "Assinatura de root.json em cache inválida.");

        var parsed = ParseAndValidateRoot(cachedRoot);
        if (!parsed.IsSuccess)
            return parsed;

        var root = parsed.Value!;
        if (!_sequenceStore.IsAcceptable(root.Sequence))
        {
            var accepted = _sequenceStore.GetAcceptedSequence();
            return CatalogReadResults.Fail<CatalogRoot>(
                CatalogFailureReason.SequenceRollback,
                $"Sequence em cache ({root.Sequence}) é menor que o já aceito ({accepted}).");
        }

        return CatalogReadResults.Ok(root, fromCache: true);
    }

    private async Task<CatalogReadResult<VerifiedPayload>> FetchOrCacheVerifiedBytesAsync(
        string cacheKey,
        Uri uri,
        long maxBytes,
        string expectedSha256,
        long? expectedSize,
        CancellationToken cancellationToken)
    {
        var cached = _cache.TryGetBytes(cacheKey);
        if (cached is not null)
        {
            if (cached.Length > maxBytes)
            {
                _cache.Remove(cacheKey);
                return CatalogReadResults.Fail<VerifiedPayload>(CatalogFailureReason.ResponseTooLarge, "Entrada em cache excede o limite permitido.");
            }

            if (expectedSize.HasValue && cached.Length != expectedSize.Value)
            {
                _cache.Remove(cacheKey);
                return CatalogReadResults.Fail<VerifiedPayload>(
                    CatalogFailureReason.SizeMismatch,
                    $"Tamanho em cache ({cached.Length}) diverge do esperado ({expectedSize.Value}).");
            }

            var cachedHash = ComputeSha256Hex(cached);
            if (!string.Equals(cachedHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                _cache.Remove(cacheKey);
                return CatalogReadResults.Fail<VerifiedPayload>(
                    CatalogFailureReason.HashMismatch,
                    $"SHA-256 em cache divergente para '{cacheKey}'.");
            }

            return CatalogReadResults.Ok(new VerifiedPayload(cached), fromCache: true);
        }

        var fetch = await FetchBytesBoundedAsync(uri, maxBytes, cancellationToken).ConfigureAwait(false);
        if (!fetch.IsSuccess)
            return CatalogReadResults.Fail<VerifiedPayload>(fetch.FailureReason, fetch.ErrorMessage!);

        var bytes = fetch.Value!;
        if (expectedSize.HasValue && bytes.Length != expectedSize.Value)
        {
            return CatalogReadResults.Fail<VerifiedPayload>(
                CatalogFailureReason.SizeMismatch,
                $"Tamanho recebido ({bytes.Length}) diverge do esperado ({expectedSize.Value}) para '{cacheKey}'.");
        }

        var actualHash = ComputeSha256Hex(bytes);
        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return CatalogReadResults.Fail<VerifiedPayload>(
                CatalogFailureReason.HashMismatch,
                $"SHA-256 divergente para '{cacheKey}'. Esperado {expectedSha256}, obtido {actualHash}.");
        }

        _cache.TryStore(cacheKey, bytes);
        return CatalogReadResults.Ok(new VerifiedPayload(bytes), fromCache: false);
    }

    private async Task<CatalogReadResult<byte[]>> FetchBytesBoundedAsync(
        Uri uri,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return CatalogReadResults.Fail<byte[]>(
                    CatalogFailureReason.NetworkError,
                    $"Falha HTTP {(int)response.StatusCode} ao ler '{uri}'.");
            }

            if (response.Content.Headers.ContentLength is { } contentLength)
            {
                if (contentLength < 0)
                    return CatalogReadResults.Fail<byte[]>(CatalogFailureReason.NetworkError, "Content-Length inválido.");

                if (contentLength > maxBytes)
                {
                    return CatalogReadResults.Fail<byte[]>(
                        CatalogFailureReason.ResponseTooLarge,
                        $"Content-Length ({contentLength} bytes) excede o limite de {maxBytes} bytes.");
                }
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var initialCapacity = response.Content.Headers.ContentLength is { } len && len > 0 && len <= int.MaxValue
                ? (int)len
                : 0;

            using var output = new MemoryStream(initialCapacity);
            var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                long total = 0;
                while (true)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, StreamBufferSize), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    total += read;
                    if (total > maxBytes)
                    {
                        return CatalogReadResults.Fail<byte[]>(
                            CatalogFailureReason.ResponseTooLarge,
                            $"Resposta excedeu o limite rígido de {maxBytes} bytes durante a leitura.");
                    }

                    output.Write(buffer, 0, read);
                }

                return CatalogReadResults.Ok(output.ToArray());
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return CatalogReadResults.Fail<byte[]>(CatalogFailureReason.Offline, $"Erro de rede ao acessar '{uri}': {ex.Message}");
        }
        catch (TaskCanceledException ex)
        {
            return CatalogReadResults.Fail<byte[]>(CatalogFailureReason.Offline, $"Timeout ao acessar '{uri}': {ex.Message}");
        }
        catch (IOException ex)
        {
            return CatalogReadResults.Fail<byte[]>(CatalogFailureReason.Offline, $"Falha de E/S ao acessar '{uri}': {ex.Message}");
        }
    }

    private static CatalogReadResult<byte[]> DecompressBrotliBounded(byte[] compressedBytes, long maxDecompressedBytes)
    {
        try
        {
            using var input = new MemoryStream(compressedBytes, writable: false);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                long total = 0;
                while (true)
                {
                    var read = brotli.Read(buffer, 0, StreamBufferSize);
                    if (read == 0)
                        break;

                    total += read;
                    if (total > maxDecompressedBytes)
                    {
                        return CatalogReadResults.Fail<byte[]>(
                            CatalogFailureReason.DecompressedTooLarge,
                            $"Conteúdo Brotli descomprimido excedeu o limite de {maxDecompressedBytes} bytes.");
                    }

                    output.Write(buffer, 0, read);
                }

                return CatalogReadResults.Ok(output.ToArray());
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (InvalidDataException ex)
        {
            return CatalogReadResults.Fail<byte[]>(CatalogFailureReason.InvalidJson, $"Stream Brotli corrompido: {ex.Message}");
        }
    }

    private static CatalogReadResult<CatalogRoot> ParseAndValidateRoot(byte[] rootBytes)
    {
        var parsed = DeserializeStrict(rootBytes, CatalogJsonContext.Default.CatalogRoot, "root.json");
        if (!parsed.IsSuccess)
            return parsed;

        var root = parsed.Value!;
        if (root.Schema < 1 || root.Schema > SupportedSchema)
        {
            return CatalogReadResults.Fail<CatalogRoot>(
                CatalogFailureReason.UnsupportedSchema,
                $"Schema de root.json ({root.Schema}) não suportado (máximo {SupportedSchema}).");
        }

        if (root.Sequence < 0 ||
            root.GeneratedUtc == default ||
            string.IsNullOrWhiteSpace(root.UpstreamCommit) ||
            root.PackageCount < 0 ||
            root.Search is null ||
            root.Search.Size < 0)
        {
            return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.InvalidJson, "Campos obrigatórios ausentes ou inválidos em root.json.");
        }

        if (!CatalogPathValidator.IsSafeRelativePath(root.Search.Path))
            return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.UnsafePath, $"Caminho inseguro em root.search.path: '{root.Search.Path}'.");

        if (!CatalogPathValidator.IsSha256Hex(root.Search.Sha256))
            return CatalogReadResults.Fail<CatalogRoot>(CatalogFailureReason.InvalidJson, "SHA-256 inválido em root.search.sha256.");

        return CatalogReadResults.Ok(root);
    }

    private static CatalogFailureReason ValidateSearchEntries(IReadOnlyList<CatalogSearchEntry> entries)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.Id) ||
                string.IsNullOrWhiteSpace(entry.Name) ||
                string.IsNullOrWhiteSpace(entry.Publisher) ||
                string.IsNullOrWhiteSpace(entry.Latest) ||
                entry.Tags is null ||
                entry.Architectures is null)
            {
                return CatalogFailureReason.InvalidJson;
            }

            if (!seen.Add(entry.Id))
                return CatalogFailureReason.InvalidJson;

            if (!CatalogPathValidator.IsSafeRelativePath(entry.Path))
                return CatalogFailureReason.UnsafePath;

            if (!CatalogPathValidator.IsSha256Hex(entry.Sha256))
                return CatalogFailureReason.InvalidJson;
        }

        return CatalogFailureReason.None;
    }

    private static (CatalogFailureReason Reason, string Message) ValidateProduct(CatalogProduct product, string expectedId)
    {
        if (product.Schema < 1 || product.Schema > SupportedSchema)
        {
            return (CatalogFailureReason.UnsupportedSchema,
                $"Schema de produto ({product.Schema}) não suportado (máximo {SupportedSchema}).");
        }

        if (string.IsNullOrWhiteSpace(product.Id) ||
            !string.Equals(product.Id, expectedId, StringComparison.OrdinalIgnoreCase) ||
            product.Source is not ("winget" or "curated") ||
            string.IsNullOrWhiteSpace(product.LatestVersion) ||
            product.Package is null ||
            string.IsNullOrWhiteSpace(product.Package.Name) ||
            string.IsNullOrWhiteSpace(product.Package.Publisher) ||
            string.IsNullOrWhiteSpace(product.Package.DefaultLocale) ||
            product.Media is null ||
            product.Versions is null ||
            product.Versions.Count == 0)
        {
            return (CatalogFailureReason.InvalidJson, "Campos obrigatórios ausentes ou inválidos no manifesto do produto.");
        }

        if (!CatalogPathValidator.IsSafeRelativePath(product.Slug))
            return (CatalogFailureReason.UnsafePath, $"Slug inseguro no manifesto do produto: '{product.Slug}'.");

        if (product.Media.Icon is not null && !CatalogPathValidator.IsSafeRelativePath(product.Media.Icon))
            return (CatalogFailureReason.UnsafePath, $"Caminho de ícone inseguro no produto: '{product.Media.Icon}'.");

        foreach (var version in product.Versions)
        {
            if (version is null || string.IsNullOrWhiteSpace(version.Version) || version.Architectures is null)
                return (CatalogFailureReason.InvalidJson, "Resumo de versão inválido no manifesto do produto.");

            if (!CatalogPathValidator.IsSafeRelativePath(version.DetailPath))
                return (CatalogFailureReason.UnsafePath, $"detailPath inseguro: '{version.DetailPath}'.");

            if (!CatalogPathValidator.IsSha256Hex(version.DetailSha256))
                return (CatalogFailureReason.InvalidJson, "detailSha256 inválido no manifesto do produto.");
        }

        return (CatalogFailureReason.None, string.Empty);
    }

    private static (CatalogFailureReason Reason, string Message) ValidateVersion(CatalogVersion version, bool allowLoopbackHttp)
    {
        if (version.Schema < 1 || version.Schema > SupportedSchema)
        {
            return (CatalogFailureReason.UnsupportedSchema,
                $"Schema de versão ({version.Schema}) não suportado (máximo {SupportedSchema}).");
        }

        if (string.IsNullOrWhiteSpace(version.Id) ||
            string.IsNullOrWhiteSpace(version.Version) ||
            version.Installers is null ||
            version.Installers.Count == 0)
        {
            return (CatalogFailureReason.InvalidJson, "Campos obrigatórios ausentes ou inválidos no manifesto da versão.");
        }

        foreach (var installer in version.Installers)
        {
            if (installer is null ||
                string.IsNullOrWhiteSpace(installer.Architecture) ||
                string.IsNullOrWhiteSpace(installer.Type) ||
                string.IsNullOrWhiteSpace(installer.Elevation) ||
                installer.Install is null ||
                string.IsNullOrWhiteSpace(installer.Install.Source) ||
                installer.NestedFiles is null ||
                installer.SuccessCodes is null ||
                installer.RebootCodes is null ||
                installer.Dependencies is null ||
                installer.WindowsFeatures is null)
            {
                return (CatalogFailureReason.InvalidJson, "Instalador com campos obrigatórios inválidos.");
            }

            if (!CatalogPathValidator.TryParseAllowedUrl(installer.Url, allowLoopbackHttp, out _))
                return (CatalogFailureReason.InvalidUrl, $"URL do instalador não é HTTPS permitida: '{installer.Url}'.");

            if (!CatalogPathValidator.IsSha256Hex(installer.Sha256))
                return (CatalogFailureReason.InvalidJson, "SHA-256 do instalador inválido.");

            foreach (var nested in installer.NestedFiles)
            {
                if (nested is null || !CatalogPathValidator.IsSafeRelativePath(nested.RelativeFilePath))
                {
                    return (CatalogFailureReason.UnsafePath,
                        $"Caminho inseguro em nestedFiles: '{nested?.RelativeFilePath}'.");
                }
            }

            foreach (var dep in installer.Dependencies)
            {
                if (dep is null || string.IsNullOrWhiteSpace(dep.Id))
                    return (CatalogFailureReason.InvalidJson, "Dependência inválida no instalador.");
            }
        }

        return (CatalogFailureReason.None, string.Empty);
    }

    private static CatalogVersionSummary? SelectVersionSummary(CatalogProduct product, string? requestedVersion)
    {
        if (string.IsNullOrWhiteSpace(requestedVersion))
        {
            return product.Versions.FirstOrDefault(v =>
                       string.Equals(v.Version, product.LatestVersion, StringComparison.OrdinalIgnoreCase))
                   ?? (product.Versions.Count > 0 ? product.Versions[0] : null);
        }

        return product.Versions.FirstOrDefault(v =>
            string.Equals(v.Version, requestedVersion, StringComparison.OrdinalIgnoreCase));
    }

    private static CatalogReadResult<T> DeserializeStrict<T>(byte[] jsonBytes, JsonTypeInfo<T> typeInfo, string label)
    {
        try
        {
            var value = JsonSerializer.Deserialize(jsonBytes, typeInfo);
            if (value is null)
                return CatalogReadResults.Fail<T>(CatalogFailureReason.InvalidJson, $"JSON de {label} nulo.");

            return CatalogReadResults.Ok(value);
        }
        catch (JsonException ex)
        {
            return CatalogReadResults.Fail<T>(CatalogFailureReason.InvalidJson, $"JSON inválido em {label}: {ex.Message}");
        }
    }

    private static bool IsOfflineOrTransient(CatalogFailureReason reason) =>
        reason is CatalogFailureReason.Offline;

    private static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static Uri EnsureTrailingSlash(Uri baseUrl)
    {
        var text = baseUrl.AbsoluteUri;
        return text.EndsWith('/') ? baseUrl : new Uri(text + "/", UriKind.Absolute);
    }

    private static void ValidateOptions(CatalogClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.BaseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.CacheDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxRootBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSignatureBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSearchCompressedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSearchDecompressedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxProductBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxVersionBytes);
        if (options.RequestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout deve ser positivo.");
    }

    private sealed record VerifiedPayload(byte[] Bytes);
}
