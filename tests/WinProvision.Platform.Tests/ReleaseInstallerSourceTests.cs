using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Updates;
using WinProvision.Platform.AutoUpdate;
using Xunit;

namespace WinProvision.Platform.Tests;

public sealed class ReleaseInstallerSourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-installer-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static FakeFeed Feed(string version, string? sha256) =>
        new(new ReleaseFetch(false, new AppRelease(version, new Uri("https://example.test/app.msi"), sha256, 3), null));

    [Fact]
    public async Task DownloadsWithThePublishedHashAndReusesTheSameFile()
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData("msi"u8));
        var downloads = new FakeDownloads();

        var first = await new ReleaseInstallerSource(Feed("2.0.0", sha256), downloads, _root).GetAsync();
        Assert.Equal(Path.Combine(_root, "WinProvision.Store-2.0.0-x64.msi"), first.Value);
        Assert.Equal(sha256, Assert.Single(downloads.Requests).ExpectedSha256);

        File.WriteAllBytes(first.Value!, "msi"u8.ToArray());
        Assert.True((await new ReleaseInstallerSource(Feed("2.0.0", sha256), downloads, _root).GetAsync()).IsSuccess);
        Assert.Single(downloads.Requests);
    }

    [Theory]
    [InlineData("1.0.18", "aa", OperationErrorCode.NotSupported)]
    [InlineData("2.0.0", null, OperationErrorCode.HashMismatch)]
    public async Task RefusesOldReleasesAndReleasesWithoutHash(string version, string? sha256, OperationErrorCode expected)
    {
        var downloads = new FakeDownloads();

        var result = await new ReleaseInstallerSource(Feed(version, sha256), downloads, _root).GetAsync();

        Assert.Equal(expected, result.ErrorCode);
        Assert.Empty(downloads.Requests);
    }
}
