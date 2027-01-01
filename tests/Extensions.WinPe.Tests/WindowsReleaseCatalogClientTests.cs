using System.Net;
using System.Net.Http.Headers;
using System.Text;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WindowsReleaseCatalogClientTests : IDisposable
{
    private readonly string _cacheDir;

    public WindowsReleaseCatalogClientTests()
    {
        _cacheDir = Directory.CreateTempSubdirectory("winpe-release-client-").FullName;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_cacheDir))
                Directory.Delete(_cacheDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private const string NewerCatalogJson = """
    {
      "schemaVersion": 1,
      "updatedAt": "2027-10-01",
      "releases": [
        {
          "id": "win11-27h2",
          "osFamily": "win11",
          "version": "27H2",
          "displayName": "Windows 11 27H2",
          "isDefault": true,
          "catalogUrl": "https://download.microsoft.com/download/new/products.xml",
          "catalogFormat": "xml"
        },
        {
          "id": "win10-22h2",
          "osFamily": "win10",
          "version": "22H2",
          "displayName": "Windows 10 22H2",
          "isDefault": true,
          "catalogUrl": "https://go.microsoft.com/fwlink/?LinkId=841361",
          "catalogFormat": "cab"
        }
      ]
    }
    """;

    [Fact]
    public async Task RefreshAsyncTreats404SilentlyAndFallsBackToEmbedded()
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var client = new WindowsReleaseCatalogClient(http, _cacheDir, new Uri("https://example.test/releases.json"));

        var result = await client.RefreshAsync();

        Assert.Equal("win11-26h2", WindowsReleaseCatalog.GetDefault(result, "win11")!.Id);
        Assert.False(File.Exists(client.CacheFilePath));
    }

    [Fact]
    public async Task RefreshAsyncSavesValidRemoteAndSendsIfNoneMatchOnNextFetch()
    {
        string? sentIfNoneMatch = null;
        var calls = 0;
        using var http = new HttpClient(new StubHandler(req =>
        {
            calls++;
            if (calls == 1)
            {
                var ok = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(NewerCatalogJson, Encoding.UTF8, "application/json"),
                };
                ok.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return ok;
            }

            sentIfNoneMatch = req.Headers.IfNoneMatch.ToString();
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        }));

        var client = new WindowsReleaseCatalogClient(http, _cacheDir, new Uri("https://example.test/releases.json"), ttl: TimeSpan.Zero);

        var first = await client.RefreshAsync();
        Assert.Equal("win11-27h2", WindowsReleaseCatalog.GetDefault(first, "win11")!.Id);
        Assert.True(File.Exists(client.CacheFilePath));

        var second = await client.RefreshAsync(force: true);
        Assert.Equal("\"v1\"", sentIfNoneMatch);
        Assert.Equal("win11-27h2", WindowsReleaseCatalog.GetDefault(second, "win11")!.Id);
    }

    [Fact]
    public async Task RefreshAsyncDiscardsInvalidOrUntrustedRemoteCatalog()
    {
        const string untrusted = """
        {
          "schemaVersion": 1,
          "updatedAt": "2028-01-01",
          "releases": [
            {
              "id": "win11-99h2",
              "osFamily": "win11",
              "version": "99H2",
              "displayName": "Fake",
              "isDefault": true,
              "catalogUrl": "https://evil.example.com/products.xml",
              "catalogFormat": "xml"
            }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(untrusted, Encoding.UTF8, "application/json"),
        }));
        var client = new WindowsReleaseCatalogClient(http, _cacheDir, new Uri("https://example.test/releases.json"));

        var result = await client.RefreshAsync();

        Assert.Equal("win11-26h2", WindowsReleaseCatalog.GetDefault(result, "win11")!.Id);
        Assert.False(File.Exists(client.CacheFilePath));
    }

    [Fact]
    public void LoadCachedOrEmbeddedPrefersEmbeddedWhenCacheIsOlder()
    {
        var client = new WindowsReleaseCatalogClient(cacheDirectory: _cacheDir);
        File.WriteAllText(client.CacheFilePath, """
        {
          "schemaVersion": 1,
          "updatedAt": "2025-01-01",
          "releases": [
            {
              "id": "win11-24h2",
              "osFamily": "win11",
              "version": "24H2",
              "displayName": "Windows 11 24H2",
              "isDefault": true,
              "catalogUrl": "https://go.microsoft.com/fwlink/?LinkId=2156292",
              "catalogFormat": "cab"
            }
          ]
        }
        """);

        var loaded = client.LoadCachedOrEmbedded();
        Assert.Equal("win11-26h2", WindowsReleaseCatalog.GetDefault(loaded, "win11")!.Id);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
