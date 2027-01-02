using System.Net;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace Provisioning.Profile.Tests;

public sealed class OemWallpaperTests
{
    private static readonly OemWallpaper First = OemWallpaperCatalog.All[0];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private sealed class Server : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public byte[]? Body { get; set; } = Jpeg;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Body is null
                ? throw new HttpRequestException("offline")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
        }
    }

    [Fact]
    public void CatalogResolvesUniqueUrlsStartingWithImg0()
    {
        Assert.Equal("https://cdn.winprovisionstore.com.br/v3/windows/wallpaper/windows-11/img0.jpg", First.Url.ToString());
        Assert.Equal(33, OemWallpaperCatalog.All.Select(w => w.Url).Distinct().Count());
    }

    [Fact]
    public void EachWindowsVersionHasItsOwnFolder()
    {
        Assert.Equal(18, OemWallpaperCatalog.For(windows10: false).Count);
        Assert.All(OemWallpaperCatalog.For(windows10: false), w => Assert.Contains("/wallpaper/windows-11/", w.Url.AbsoluteUri));
        Assert.Equal(15, OemWallpaperCatalog.For(windows10: true).Count);
        Assert.All(OemWallpaperCatalog.For(windows10: true), w => Assert.Contains("/wallpaper/windows-10/", w.Url.AbsoluteUri));
    }

    [Fact]
    public async Task DownloadsOnceThenServesTheCacheEvenOffline()
    {
        using var folder = new TempFolder();
        var server = new Server();
        var cache = new OemWallpaperCache(new HttpClient(server), folder.Path);

        var first = await cache.GetFileAsync(First);
        server.Body = null;
        var second = await cache.GetFileAsync(First);

        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(First.Url, Assert.Single(server.Requests));
    }

    [Fact]
    public async Task OfflineOrNonImageFailsWithoutCachingAndRetriesLater()
    {
        using var folder = new TempFolder();
        var server = new Server { Body = null };
        var cache = new OemWallpaperCache(new HttpClient(server), folder.Path);

        Assert.False((await cache.GetFileAsync(First)).IsSuccess);
        server.Body = "<html>"u8.ToArray();
        Assert.False((await cache.GetFileAsync(First)).IsSuccess);
        Assert.Empty(Directory.GetFiles(folder.Path));

        server.Body = Jpeg;
        Assert.True((await cache.GetFileAsync(First)).IsSuccess);
    }

    [Fact]
    public async Task StoreCopiesByHashWithoutDuplicates()
    {
        using var folder = new TempFolder();
        var source = Path.Combine(folder.Path, "cached.jpg");
        await File.WriteAllBytesAsync(source, Jpeg);

        var first = await OemWallpaperCache.StoreAsync(First, source, folder.Path);
        var second = await OemWallpaperCache.StoreAsync(OemWallpaperCatalog.All[1], source, folder.Path);

        var item = first.Value!;
        Assert.Equal($"wallpapers/{item.Sha256}.jpg", item.RelativePath);
        Assert.Equal(item.RelativePath, second.Value!.RelativePath);
        Assert.Single(Directory.GetFiles(Path.Combine(folder.Path, "wallpapers")));
    }
}
