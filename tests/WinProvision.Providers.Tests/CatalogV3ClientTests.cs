using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class CatalogV3ClientTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "wp-catalog-v3-" + Guid.NewGuid().ToString("N"));

    private static string FixtureRoot => Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "CatalogV3");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public async Task HappyPathReadsRootWithSingleRetrySearchProductAndVersion()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 10);

        var rootCalls = 0;
        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
            {
                rootCalls++;
                // Simula janela não atômica na 1ª leitura: root.json novo com assinatura ainda do antigo.
                if (rootCalls == 1)
                    return StubCatalogHandler.OkBytes(BuildSyntheticCatalog(ecdsa, sequence: 11).RootBytes);
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            }

            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);

            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);

            if (path.EndsWith("/" + catalog.ProductPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.ProductBytes);

            if (path.EndsWith("/" + catalog.VersionFullPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.VersionBytes);

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = CreateClient(publicPem, handler);

        var full = await client.GetPackageWithVersionAsync("Example.App");
        Assert.True(full.IsSuccess, full.ErrorMessage);
        Assert.False(full.FromCache);
        Assert.Equal(2, rootCalls);
        Assert.Equal("Example.App", full.Value!.Product.Id);
        Assert.Equal("1.2.3", full.Value.Version.Version);
        Assert.Single(full.Value.Version.Installers);

        var status = client.GetCachedStatus();
        Assert.True(status.HasCachedRoot);
        Assert.True(status.IsSignatureValid);
        Assert.Equal(10, status.AcceptedSequence);
        Assert.Equal(10, status.CachedRootSequence);
        Assert.Equal(1, status.PackageCount);
    }

    [Fact]
    public async Task InvalidSignatureIsRejectedAfterRetry()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildSyntheticCatalog(signer, sequence: 5);

        var rootRequests = 0;
        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
            {
                rootRequests++;
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            }

            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(Encoding.UTF8.GetBytes("AAAA"));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = CreateClient(otherKey.ExportSubjectPublicKeyInfoPem(), handler);
        var result = await client.GetRootAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogFailureReason.InvalidSignature, result.FailureReason);
        Assert.Equal(2, rootRequests);
    }

    [Fact]
    public async Task ProductionKeyRejectsCatalogSignedByAnotherKey()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildSyntheticCatalog(signer, sequence: 1);
        var handler = CreateServingHandler(catalog);

        var options = new CatalogClientOptions
        {
            CacheDirectory = Path.Combine(_tempRoot, "production-key-cache")
        };

        using var client = new CatalogClient(options, handler);
        var result = await client.GetRootAsync();

        Assert.False(result.IsSuccess);
        Assert.True(CatalogSignatureVerifier.HasValidPublicKey(CatalogSignatureVerifier.ProductionPublicKeyPem));
        Assert.Equal(CatalogFailureReason.InvalidSignature, result.FailureReason);
    }

    [Fact]
    public async Task SearchHashMismatchIsRejected()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 1);

        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
            {
                var tampered = catalog.SearchBrotliBytes.ToArray();
                tampered[0] ^= 0xFF;
                return StubCatalogHandler.OkBytes(tampered);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = CreateClient(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);
        var root = await client.GetRootAsync();
        Assert.True(root.IsSuccess);

        var search = await client.GetSearchAsync(root.Value!);
        Assert.False(search.IsSuccess);
        Assert.Equal(CatalogFailureReason.HashMismatch, search.FailureReason);
    }

    [Fact]
    public async Task ProductHashMismatchIsRejected()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 1);

        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);
            if (path.EndsWith("/" + catalog.ProductPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(Encoding.UTF8.GetBytes("{}"));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = CreateClient(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);
        var result = await client.GetPackageWithVersionAsync("Example.App");

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogFailureReason.HashMismatch, result.FailureReason);
    }

    [Fact]
    public async Task VersionHashMismatchIsRejected()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 1);

        var handler = new StubCatalogHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);
            if (path.EndsWith("/" + catalog.ProductPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.ProductBytes);
            if (path.EndsWith("/" + catalog.VersionFullPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(Encoding.UTF8.GetBytes("{}"));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = CreateClient(ecdsa.ExportSubjectPublicKeyInfoPem(), handler);
        var result = await client.GetPackageWithVersionAsync("Example.App");

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogFailureReason.HashMismatch, result.FailureReason);
    }

    [Fact]
    public async Task LowerSequenceIsRejectedAndEqualSequenceIsAccepted()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var activeCatalog = BuildSyntheticCatalog(ecdsa, sequence: 20);
        var handler = CreateServingHandler(activeCatalog);

        using var client = CreateClient(publicPem, handler);
        var first = await client.GetRootAsync();
        Assert.True(first.IsSuccess);

        // Igual sequence com assinatura válida continua aceito.
        var equalResult = await client.GetRootAsync();
        Assert.True(equalResult.IsSuccess);

        // Sequence menor é rejeitado como rollback.
        activeCatalog = BuildSyntheticCatalog(ecdsa, sequence: 19);
        handler.SetResponder(CreateServingHandler(activeCatalog).Responder);

        var rollback = await client.GetRootAsync();
        Assert.False(rollback.IsSuccess);
        Assert.Equal(CatalogFailureReason.SequenceRollback, rollback.FailureReason);
    }

    [Fact]
    public async Task UnsupportedNewSchemaInRootProductAndVersionIsRejected()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();

        // 1. Root com schema = 4
        var rootV4 = BuildSyntheticCatalog(ecdsa, sequence: 1, rootSchema: 4);
        using (var client = CreateClient(publicPem, CreateServingHandler(rootV4), cacheSubDir: "schema-root"))
        {
            var res = await client.GetRootAsync();
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsupportedSchema, res.FailureReason);
        }

        // 2. Product com schema = 4
        var prodV4 = BuildSyntheticCatalog(ecdsa, sequence: 1, productSchema: 4);
        using (var client = CreateClient(publicPem, CreateServingHandler(prodV4), cacheSubDir: "schema-prod"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsupportedSchema, res.FailureReason);
        }

        // 3. Version com schema = 4
        var verV4 = BuildSyntheticCatalog(ecdsa, sequence: 1, versionSchema: 4);
        using (var client = CreateClient(publicPem, CreateServingHandler(verV4), cacheSubDir: "schema-ver"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsupportedSchema, res.FailureReason);
        }
    }

    [Theory]
    [InlineData("../search/search.json.br")]
    [InlineData("/0/example/app.json")]
    [InlineData("0\\example\\app.json")]
    [InlineData("./app.json")]
    [InlineData("0/example//app.json")]
    [InlineData("")]
    public void UnsafePathsAreRejectedByValidator(string unsafePath)
    {
        Assert.False(CatalogPathValidator.IsSafeRelativePath(unsafePath));
    }

    [Fact]
    public async Task UnsafePathsInRootProductAndVersionAreRejected()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();

        var badRoot = BuildSyntheticCatalog(ecdsa, sequence: 1, searchPathOverride: "../search/evil.json.br");
        using (var client = CreateClient(publicPem, CreateServingHandler(badRoot), cacheSubDir: "path-root"))
        {
            var res = await client.GetRootAsync();
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsafePath, res.FailureReason);
        }

        var badVersionDetail = BuildSyntheticCatalog(ecdsa, sequence: 1, detailPathOverride: "../../evil.json");
        using (var client = CreateClient(publicPem, CreateServingHandler(badVersionDetail), cacheSubDir: "path-detail"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsafePath, res.FailureReason);
        }

        var badNested = BuildSyntheticCatalog(ecdsa, sequence: 1, nestedFilePathOverride: "..\\evil.exe");
        using (var client = CreateClient(publicPem, CreateServingHandler(badNested), cacheSubDir: "path-nested"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.UnsafePath, res.FailureReason);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedResponseIsRejectedWithAndWithoutContentLength(bool includeContentLengthHeader)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var bigPayload = new byte[2048];
        Random.Shared.NextBytes(bigPayload);

        var handler = new StubCatalogHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/root.json", StringComparison.Ordinal))
            {
                if (includeContentLengthHeader)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(bigPayload)
                    };
                }

                // Sem Content-Length (stream não-seekable)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new NonSeekableMemoryStream(bigPayload))
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var options = new CatalogClientOptions
        {
            CacheDirectory = Path.Combine(_tempRoot, "oversize-" + includeContentLengthHeader),
            MaxRootBytes = 512,
            TestPublicKeyPem = publicPem
        };

        using var client = new CatalogClient(options, handler);
        var result = await client.GetRootAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(CatalogFailureReason.ResponseTooLarge, result.FailureReason);
    }

    [Fact]
    public async Task BrotliBombIsRejectedWithDecompressedTooLarge()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();

        // 1 MiB de zeros comprimido com Brotli fica minúsculo (< 1 KiB), mas excede MaxSearchDecompressedBytes (4 KiB).
        var hugePlain = new byte[1024 * 1024];
        var compressedBomb = CompressBrotli(hugePlain);
        Assert.True(compressedBomb.Length < 4096);

        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 1, customSearchCompressed: compressedBomb);
        var options = new CatalogClientOptions
        {
            CacheDirectory = Path.Combine(_tempRoot, "brotli-bomb"),
            MaxSearchCompressedBytes = 64 * 1024,
            MaxSearchDecompressedBytes = 4096,
            TestPublicKeyPem = publicPem
        };

        using var client = new CatalogClient(options, CreateServingHandler(catalog));
        var root = await client.GetRootAsync();
        Assert.True(root.IsSuccess);

        var search = await client.GetSearchAsync(root.Value!);
        Assert.False(search.IsSuccess);
        Assert.Equal(CatalogFailureReason.DecompressedTooLarge, search.FailureReason);
    }

    [Fact]
    public async Task NonHttpsUrlIsRejectedForBaseUrlAndInstallerUrl()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();

        // 1. BaseUrl HTTP não-loopback rejeitada
        var httpOptions = new CatalogClientOptions
        {
            BaseUrl = new Uri("http://example.invalid/v3/winget/"),
            CacheDirectory = Path.Combine(_tempRoot, "http-base"),
            TestPublicKeyPem = publicPem,
            AllowLoopbackHttpForTesting = true
        };
        using (var client = new CatalogClient(httpOptions, new StubCatalogHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))))
        {
            var res = await client.GetRootAsync();
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.InvalidUrl, res.FailureReason);
        }

        // 2. installer.url HTTP rejeitada
        var httpInstallerCatalog = BuildSyntheticCatalog(ecdsa, sequence: 1, installerUrlOverride: "http://example.invalid/setup.exe");
        using (var client = CreateClient(publicPem, CreateServingHandler(httpInstallerCatalog), cacheSubDir: "http-installer"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.InvalidUrl, res.FailureReason);
        }

        // 3. installer.url file:// rejeitada
        var fileInstallerCatalog = BuildSyntheticCatalog(ecdsa, sequence: 1, installerUrlOverride: "file:///C:/temp/setup.exe");
        using (var client = CreateClient(publicPem, CreateServingHandler(fileInstallerCatalog), cacheSubDir: "file-installer"))
        {
            var res = await client.GetPackageWithVersionAsync("Example.App");
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.InvalidUrl, res.FailureReason);
        }
    }

#if DEBUG
    [Theory]
    [InlineData("http://127.0.0.1:8080/v3/winget/")]
    [InlineData("http://localhost:8080/v3/winget/")]
    [InlineData("http://[::1]:8080/v3/winget/")]
    public async Task LoopbackHttpIsAllowedInDebugOnlyWhenExplicitlyEnabled(string loopbackUrl)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 1);

        var disallowedOptions = new CatalogClientOptions
        {
            BaseUrl = new Uri(loopbackUrl),
            CacheDirectory = Path.Combine(_tempRoot, "loopback-off-" + Guid.NewGuid().ToString("N")),
            TestPublicKeyPem = publicPem,
            AllowLoopbackHttpForTesting = false
        };

        using (var disallowedClient = new CatalogClient(disallowedOptions, CreateServingHandler(catalog)))
        {
            var res = await disallowedClient.GetRootAsync();
            Assert.False(res.IsSuccess);
            Assert.Equal(CatalogFailureReason.InvalidUrl, res.FailureReason);
        }

        var allowedOptions = new CatalogClientOptions
        {
            BaseUrl = new Uri(loopbackUrl),
            CacheDirectory = Path.Combine(_tempRoot, "loopback-on-" + Guid.NewGuid().ToString("N")),
            TestPublicKeyPem = publicPem,
            AllowLoopbackHttpForTesting = true
        };

        using (var allowedClient = new CatalogClient(allowedOptions, CreateServingHandler(catalog)))
        {
            var res = await allowedClient.GetRootAsync();
            Assert.True(res.IsSuccess, res.ErrorMessage);
        }
    }
#endif

    [Fact]
    public async Task LiarContentLengthSmallerThanActualBodyIsRejectedWhenExceedingMaxBytes()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var bigPayload = new byte[2048];
        Random.Shared.NextBytes(bigPayload);

        var handler = new StubCatalogHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/root.json", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new LiarLengthContent(bigPayload, claimedLength: 100)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var options = new CatalogClientOptions
        {
            CacheDirectory = Path.Combine(_tempRoot, "liar-length"),
            MaxRootBytes = 512,
            TestPublicKeyPem = publicPem
        };

        using var client = new CatalogClient(options, handler);
        var res = await client.GetRootAsync();

        Assert.False(res.IsSuccess);
        Assert.Equal(CatalogFailureReason.ResponseTooLarge, res.FailureReason);
    }

    [Fact]
    public async Task OfflineRejectsTamperedCachedArtifactHash()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 7);

        using (var onlineClient = CreateClient(publicPem, CreateServingHandler(catalog), cacheSubDir: "offline-tamper-prod"))
        {
            Assert.True((await onlineClient.GetPackageWithVersionAsync("Example.App")).IsSuccess);
        }

        // Corrompe apenas o produto em cache (mantendo root.json e root.json.sig íntegros).
        var cacheDir = Path.Combine(_tempRoot, "offline-tamper-prod");
        var productKeyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(catalog.ProductPath)));
        var cachedProductFile = Path.Combine(cacheDir, productKeyHash + ".cache");
        Assert.True(File.Exists(cachedProductFile));
        File.WriteAllBytes(cachedProductFile, Encoding.UTF8.GetBytes("{\"tampered\":true}"));

        var offlineHandler = new StubCatalogHandler(_ => throw new HttpRequestException("offline"));
        using var offlineClient = CreateClient(publicPem, offlineHandler, cacheSubDir: "offline-tamper-prod");
        var res = await offlineClient.GetPackageWithVersionAsync("Example.App");

        Assert.False(res.IsSuccess);
        Assert.Equal(CatalogFailureReason.HashMismatch, res.FailureReason);
    }

    [Fact]
    public async Task OfflineUsesVerifiedCacheAndFailsWithOfflineWhenCacheMissing()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 7);

        var offlineHandler = new StubCatalogHandler(_ => throw new HttpRequestException("offline"));
        using (var emptyClient = CreateClient(publicPem, offlineHandler, cacheSubDir: "offline-empty"))
        {
            var miss = await emptyClient.GetRootAsync();
            Assert.False(miss.IsSuccess);
            Assert.Equal(CatalogFailureReason.Offline, miss.FailureReason);
        }

        var cacheDir = Path.Combine(_tempRoot, "offline-populated");
        var toggleHandler = CreateServingHandler(catalog);
        using (var onlineClient = CreateClient(publicPem, toggleHandler, cacheSubDir: "offline-populated"))
        {
            var onlineRes = await onlineClient.GetPackageWithVersionAsync("Example.App");
            Assert.True(onlineRes.IsSuccess, onlineRes.ErrorMessage);
            Assert.False(onlineRes.FromCache);
        }

        // Novo cliente, mesma pasta de cache, rede totalmente offline -> revalida assinatura e hashes e entrega do cache.
        using (var offlineClient = CreateClient(publicPem, offlineHandler, cacheSubDir: "offline-populated"))
        {
            var cachedRes = await offlineClient.GetPackageWithVersionAsync("Example.App");
            Assert.True(cachedRes.IsSuccess, cachedRes.ErrorMessage);
            Assert.True(cachedRes.FromCache);
            Assert.Equal("Example.App", cachedRes.Value!.Product.Id);
            Assert.Equal("1.2.3", cachedRes.Value.Version.Version);
        }

        Assert.True(Directory.Exists(cacheDir));
    }

    [Fact]
    public async Task OfflineRejectsTamperedCachedRootSignature()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 7);

        using (var onlineClient = CreateClient(publicPem, CreateServingHandler(catalog), cacheSubDir: "offline-tamper"))
        {
            Assert.True((await onlineClient.GetRootAsync()).IsSuccess);
        }

        // Corrompe um dos arquivos .cache (root.json ou root.json.sig) no disco.
        var cacheDir = Path.Combine(_tempRoot, "offline-tamper");
        foreach (var file in Directory.GetFiles(cacheDir, "*.cache"))
        {
            File.WriteAllBytes(file, Encoding.UTF8.GetBytes("tampered"));
        }

        var offlineHandler = new StubCatalogHandler(_ => throw new HttpRequestException("offline"));
        using var offlineClient = CreateClient(publicPem, offlineHandler, cacheSubDir: "offline-tamper");
        var res = await offlineClient.GetRootAsync();

        Assert.False(res.IsSuccess);
        Assert.Equal(CatalogFailureReason.InvalidSignature, res.FailureReason);
    }

    [Fact]
    public void BoundedDiskCacheEvictsOldestEntriesWhenExceedingMaxBytes()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        var cache = new CatalogDiskCache(
            Path.Combine(_tempRoot, "lru-cache"),
            maxBytes: 250,
            maxEntryBytes: 120,
            clock: clock);

        Assert.True(cache.TryStore("k1", new byte[100]));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(cache.TryStore("k2", new byte[100]));
        clock.Advance(TimeSpan.FromSeconds(10));

        // Toca k1 para torná-lo mais recente que k2.
        Assert.NotNull(cache.TryGetBytes("k1"));
        clock.Advance(TimeSpan.FromSeconds(10));

        // k3 (100 bytes) força remoção do mais antigo (k2), mantendo k1 e k3 (200 <= 250).
        Assert.True(cache.TryStore("k3", new byte[100]));

        Assert.True(cache.TotalBytes <= 250);
        Assert.Equal(2, cache.EntryCount);
        Assert.NotNull(cache.TryGetBytes("k1"));
        Assert.Null(cache.TryGetBytes("k2"));
        Assert.NotNull(cache.TryGetBytes("k3"));

        // Entrada acima de maxEntryBytes falha sem sujar o cache.
        Assert.False(cache.TryStore("too-big", new byte[121]));
        Assert.Equal(2, cache.EntryCount);
    }

    [Fact]
    public async Task UnknownFieldsInRootProductAndVersionAreIgnored()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        var catalog = BuildSyntheticCatalog(ecdsa, sequence: 3, includeUnknownFields: true);

        using var client = CreateClient(publicPem, CreateServingHandler(catalog), cacheSubDir: "unknown-fields");
        var res = await client.GetPackageWithVersionAsync("Example.App");

        Assert.True(res.IsSuccess, res.ErrorMessage);
        Assert.Equal("Example.App", res.Value!.Product.Id);
    }

    [Fact]
    public void AllValidFixturesDeserializeViaCatalogJsonContext()
    {
        var validDir = Path.Combine(FixtureRoot, "valid");
        var testPublicPem = File.ReadAllText(Path.Combine(FixtureRoot, "keys", "test-only-public.pem"));
        Assert.True(CatalogSignatureVerifier.HasValidPublicKey(testPublicPem));

        var rootBytes = File.ReadAllBytes(Path.Combine(validDir, "root.json"));
        var root = JsonSerializer.Deserialize(rootBytes, CatalogJsonContext.Default.CatalogRoot);
        Assert.NotNull(root);
        Assert.Equal(3, root!.Schema);
        Assert.Equal(128, root.Sequence);

        var searchBytes = File.ReadAllBytes(Path.Combine(validDir, "search.json"));
        var searchEntries = JsonSerializer.Deserialize(searchBytes, CatalogJsonContext.Default.ListCatalogSearchEntry);
        Assert.NotNull(searchEntries);
        Assert.Equal(4, searchEntries!.Count);

        foreach (var productFile in Directory.GetFiles(validDir, "product.*.json"))
        {
            var bytes = File.ReadAllBytes(productFile);
            var product = JsonSerializer.Deserialize(bytes, CatalogJsonContext.Default.CatalogProduct);
            Assert.NotNull(product);
            Assert.Equal(3, product!.Schema);
            Assert.NotEmpty(product.Versions);
        }

        foreach (var versionFile in Directory.GetFiles(validDir, "version.*.json"))
        {
            var bytes = File.ReadAllBytes(versionFile);
            var version = JsonSerializer.Deserialize(bytes, CatalogJsonContext.Default.CatalogVersion);
            Assert.NotNull(version);
            Assert.Equal(3, version!.Schema);
            Assert.NotEmpty(version.Installers);
        }
    }

    private CatalogClient CreateClient(
        string publicKeyPem,
        HttpMessageHandler handler,
        string cacheSubDir = "default")
    {
        var options = new CatalogClientOptions
        {
            CacheDirectory = Path.Combine(_tempRoot, cacheSubDir),
            TestPublicKeyPem = publicKeyPem
        };

        return new CatalogClient(options, handler);
    }

    private static StubCatalogHandler CreateServingHandler(SyntheticCatalog catalog) =>
        new(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/root.json", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootBytes);
            if (path.EndsWith("/root.json.sig", StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.RootSigBytes);
            if (path.EndsWith("/" + catalog.SearchPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.SearchBrotliBytes);
            if (path.EndsWith("/" + catalog.ProductPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.ProductBytes);
            if (path.EndsWith("/" + catalog.VersionFullPath, StringComparison.Ordinal))
                return StubCatalogHandler.OkBytes(catalog.VersionBytes);

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    private static SyntheticCatalog BuildSyntheticCatalog(
        ECDsa signer,
        long sequence,
        int rootSchema = 3,
        int productSchema = 3,
        int versionSchema = 3,
        string? searchPathOverride = null,
        string? detailPathOverride = null,
        string? nestedFilePathOverride = null,
        string? installerUrlOverride = null,
        byte[]? customSearchCompressed = null,
        bool includeUnknownFields = false)
    {
        var extraField = includeUnknownFields ? """ "futureField": { "nested": [1, 2, 3] }, """ : string.Empty;
        var nestedFilesJson = nestedFilePathOverride is null
            ? "[]"
            : $$"""[{ "relativeFilePath": "{{EscapeJson(nestedFilePathOverride)}}", "portableCommandAlias": null }]""";

        var installerUrl = installerUrlOverride ?? "https://example.invalid/example/app/1.2.3/setup.exe";
        var versionJson = $$"""
            {
              {{extraField}}
              "schema": {{versionSchema}},
              "id": "Example.App",
              "version": "1.2.3",
              "installers": [
                {
                  {{extraField}}
                  "architecture": "x64",
                  "scope": "machine",
                  "locale": "en-US",
                  "type": "inno",
                  "nestedType": null,
                  "nestedFiles": {{nestedFilesJson}},
                  "url": "{{EscapeJson(installerUrl)}}",
                  "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                  "install": {
                    "installable": true,
                    "reason": null,
                    "silentArgs": "/VERYSILENT /NORESTART",
                    "customArgs": null,
                    "source": "type-default"
                  },
                  "elevation": "required",
                  "successCodes": [0],
                  "rebootCodes": [3010],
                  "dependencies": [],
                  "windowsFeatures": [],
                  "minimumOS": null,
                  "productCode": null,
                  "upgradeCode": null,
                  "displayName": "Example App",
                  "displayVersion": "1.2.3",
                  "upgradeBehavior": "install"
                }
              ]
            }
            """;

        var versionBytes = Encoding.UTF8.GetBytes(versionJson);
        var versionSha = Convert.ToHexStringLower(SHA256.HashData(versionBytes));
        var detailPath = detailPathOverride ?? $"@versions/1.2.3/app.{versionSha[..8]}.json";
        var productDir = "e/example/app";
        var versionFullPath = $"{productDir}/{detailPath}";

        var productJson = $$"""
            {
              {{extraField}}
              "schema": {{productSchema}},
              "id": "Example.App",
              "source": "winget",
              "slug": "{{productDir}}",
              "latestVersion": "1.2.3",
              "architectures": ["x64"],
              "package": {
                "name": "Example App",
                "publisher": "Example Corp",
                "author": "Example Corp",
                "moniker": "exampleapp",
                "defaultLocale": "en-US",
                "description": "Test app",
                "tags": ["utility"],
                "documentations": ["https://example.invalid/docs"],
                "locales": { "pt-BR": { "description": "App de teste", "longDescription": null } }
              },
              "media": { "icon": "icon-12345678.png", "screenshots": [] },
              "versions": [
                {
                  "version": "1.2.3",
                  "architectures": ["x64"],
                  "releaseDate": "2026-12-23",
                  "detailPath": "{{EscapeJson(detailPath)}}",
                  "detailSha256": "{{versionSha}}"
                }
              ]
            }
            """;

        var productBytes = Encoding.UTF8.GetBytes(productJson);
        var productSha = Convert.ToHexStringLower(SHA256.HashData(productBytes));
        var productPath = $"{productDir}/app.{productSha[..8]}.json";

        var searchJson = $$"""
            [
              {
                {{extraField}}
                "id": "Example.App",
                "name": "Example App",
                "publisher": "Example Corp",
                "moniker": "exampleapp",
                "tags": ["utility"],
                "latest": "1.2.3",
                "architectures": ["x64"],
                "path": "{{productPath}}",
                "sha256": "{{productSha}}"
              }
            ]
            """;

        var searchBrotliBytes = customSearchCompressed ?? CompressBrotli(Encoding.UTF8.GetBytes(searchJson));
        var searchSha = Convert.ToHexStringLower(SHA256.HashData(searchBrotliBytes));
        var searchPath = searchPathOverride ?? $"search/search.{searchSha[..8]}.json.br";

        var rootJson = $$"""
            {
              {{extraField}}
              "schema": {{rootSchema}},
              "sequence": {{sequence}},
              "generatedUtc": "2026-12-23T12:00:00Z",
              "upstreamCommit": "0123456789abcdef0123456789abcdef01234567",
              "search": {
                "path": "{{EscapeJson(searchPath)}}",
                "sha256": "{{searchSha}}",
                "size": {{searchBrotliBytes.Length}}
              },
              "packageCount": 1
            }
            """;

        var rootBytes = Encoding.UTF8.GetBytes(rootJson);
        var sigDer = signer.SignData(rootBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var rootSigBytes = Encoding.UTF8.GetBytes(Convert.ToBase64String(sigDer));

        return new SyntheticCatalog(
            rootBytes,
            rootSigBytes,
            searchPath,
            searchBrotliBytes,
            productPath,
            productBytes,
            versionFullPath,
            versionBytes);
    }

    private static byte[] CompressBrotli(byte[] input)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            brotli.Write(input, 0, input.Length);
        }

        return output.ToArray();
    }

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private sealed record SyntheticCatalog(
        byte[] RootBytes,
        byte[] RootSigBytes,
        string SearchPath,
        byte[] SearchBrotliBytes,
        string ProductPath,
        byte[] ProductBytes,
        string VersionFullPath,
        byte[] VersionBytes);

    private sealed class StubCatalogHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; private set; } = responder;

        public void SetResponder(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
            Responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Responder(request));

        public static HttpResponseMessage OkBytes(byte[] bytes)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return response;
        }
    }

    private sealed class NonSeekableMemoryStream(byte[] buffer) : MemoryStream(buffer, writable: false)
    {
        public override bool CanSeek => false;
    }

    private sealed class LiarLengthContent(byte[] actualBytes, long claimedLength) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(actualBytes, 0, actualBytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = claimedLength;
            return true;
        }
    }

    private sealed class TestTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;

        public void Advance(TimeSpan delta) => _now += delta;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
