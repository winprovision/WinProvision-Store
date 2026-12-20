using System.Text;
using WinProvision.Platform.CloudSync;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class CloudSyncManifestTests
{
    private static SyncFileEntry Entry(string content) =>
        new(SyncHashing.Sha256(Encoding.UTF8.GetBytes(content)), content.Length, DateTimeOffset.UnixEpoch);

    [Fact]
    public void ManifestRoundTrips()
    {
        var manifest = SyncManifest.Empty with { UpdatedAtUtc = DateTimeOffset.UnixEpoch };
        manifest.Files[SyncPaths.Profile("dev")] = Entry("a");

        var read = SyncManifest.Parse(manifest.ToUtf8());

        Assert.NotNull(read);
        Assert.Equal(manifest.UpdatedAtUtc, read.UpdatedAtUtc);
        Assert.Equal(manifest.Files, read.Files);
        Assert.Contains("\"schemaVersion\"", Encoding.UTF8.GetString(manifest.ToUtf8()), StringComparison.Ordinal);
    }

    [Fact]
    public void SameImageHasOneWallpaperPath()
    {
        var sha = SyncHashing.Sha256([1, 2, 3]);
        Assert.Equal(SyncPaths.Wallpaper(sha, ".PNG"), SyncPaths.Wallpaper(sha.ToUpperInvariant(), ".png"));
    }

    [Theory]
    [InlineData("../x.json")]
    [InlineData("profiles/../x.json")]
    [InlineData("profiles/..")]
    [InlineData("profiles\\x.json")]
    [InlineData("/profiles/x.json")]
    [InlineData("other/x.json")]
    [InlineData("wallpapers/abc.png")]
    public void RejectsUnsafePaths(string path)
    {
        Assert.False(SyncPaths.IsValid(path));
        var manifest = SyncManifest.Empty;
        manifest.Files[path] = Entry("a");
        Assert.Null(SyncManifest.Parse(manifest.ToUtf8()));
    }

    [Fact]
    public void DiffClassifiesEveryPath()
    {
        var local = new Dictionary<string, SyncFileEntry> { ["a"] = Entry("1"), ["b"] = Entry("2"), ["c"] = Entry("3") };
        var remote = new Dictionary<string, SyncFileEntry> { ["b"] = Entry("2"), ["c"] = Entry("x"), ["d"] = Entry("4") };

        var diff = SyncDiff.Compare(local, remote);

        Assert.Equal(["a"], diff.Added);
        Assert.Equal(["c"], diff.Modified);
        Assert.Equal(["d"], diff.Deleted);
        Assert.Equal(["b"], diff.Unchanged);
    }
}
