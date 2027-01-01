using System.Net;
using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Platform.AutoUpdate;
using Xunit;

namespace WinProvision.Platform.Tests;

/// <summary>BLOCO-720: o MSI da release oficial da versão em execução, só com SHA-256.</summary>
public sealed class OfficialInstallerProviderTests : IDisposable
{
    private const string Msi = "WinProvision.Store-2.1.0-x64.msi";
    private static readonly string Hash = new('a', 64);

    private readonly string _directory = Directory.CreateTempSubdirectory("wp-official-msi-").FullName;
    private readonly Downloads _downloads = new();
    private readonly List<string> _requested = [];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private OfficialInstallerProvider Provider(HttpStatusCode status = HttpStatusCode.OK, bool checksum = true, string version = "2.1.0.0")
    {
        var sidecar = checksum ? $$""",{"name":"{{Msi}}.sha256","browser_download_url":"https://example.test/sha","size":99}""" : "";
        var release = $$"""{"tag_name":"v2.1.0","assets":[{"name":"{{Msi}}","browser_download_url":"https://example.test/msi","size":3}{{sidecar}}]}""";
        var http = new HttpClient(new StubHandler(request =>
        {
            _requested.Add(request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(request.RequestUri.AbsolutePath == "/sha" ? $"{Hash}  {Msi}" : release),
            };
        }));
        return new OfficialInstallerProvider(http, _downloads, Version.Parse(version), _directory);
    }

    [Fact]
    public async Task ItDownloadsTheMsiOfTheRunningVersionWithThePublishedHash()
    {
        var result = await Provider().GetAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(Path.Combine(_directory, Msi), result.Value);
        Assert.Equal("https://api.github.com/repos/winprovision/WinProvision-Store/releases/tags/v2.1.0", _requested[0]);
        Assert.Equal(Hash, _downloads.Request!.ExpectedSha256);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.OK, false)]
    public async Task WithoutTheReleaseOrItsHashNothingIsDownloaded(HttpStatusCode status, bool checksum)
    {
        var result = await Provider(status, checksum).GetAsync();

        Assert.False(result.IsSuccess);
        Assert.Null(_downloads.Request);
    }

    [Theory]
    [InlineData("2.0.0.0")]
    [InlineData("1.0.18")]
    [InlineData("2.0")]
    public async Task ReleasesWithoutProvisioningAreNeverDownloaded(string version)
    {
        var result = await Provider(version: version).GetAsync();

        Assert.Equal(OperationErrorCode.NotSupported, result.ErrorCode);
        Assert.Empty(_requested);
        Assert.Null(_downloads.Request);
    }

    [Fact]
    public async Task ATimeoutIsANetworkFailureAndARealCancellationIsNotSwallowed()
    {
        var provider = new OfficialInstallerProvider(
            new HttpClient(new StubHandler(_ => throw new TaskCanceledException("tempo esgotado"))),
            _downloads, new Version(2, 1, 0), _directory);

        Assert.Equal(OperationErrorCode.NetworkUnavailable, (await provider.GetAsync()).ErrorCode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetAsync(cancellationToken: new CancellationToken(canceled: true)));
    }

    private sealed class Downloads : IDownloadService
    {
        public DownloadRequest? Request { get; private set; }

        public Task<OperationResult> DownloadAsync(DownloadRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(OperationResult.Ok());
        }
    }
}
