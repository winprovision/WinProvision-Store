using System.Net;
using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WindowsImageCatalogTests
{
    private const string Sha1 = "5434b255e8400091d7d883a18fb104278de5db5c";
    private const string Url = "http://dl.delivery.mp.microsoft.com/filestreamingservice/files/x/win_pt-br.esd";

    private static string Entry(string edition, string url = Url, string name = "win_pt-br.esd", string sha1 = Sha1) =>
        $"<File><FileName>{name}</FileName><LanguageCode>pt-br</LanguageCode><Edition>{edition}</Edition>" +
        $"<Architecture>x64</Architecture><Size>4515044747</Size><Sha1>{sha1}</Sha1><FilePath>{url}</FilePath></File>";

    private static MemoryStream Xml(params string[] files) =>
        new(Encoding.UTF8.GetBytes($"<MCT><Files>{string.Concat(files)}</Files></MCT>"));

    [Fact]
    public void ParseGroupsEditionsOfTheSameFile()
    {
        var result = WindowsImageCatalog.Parse(Xml(Entry("Professional"), Entry("Core")));

        var image = Assert.Single(result.Value!);
        Assert.Equal(["Professional", "Core"], image.Editions);
        Assert.Equal(4515044747, image.SizeBytes);
        Assert.Equal("x64", image.Architecture);
    }

    [Fact]
    public void ParsePrefersSha256()
    {
        var sha256 = new string('a', 64);
        var entry = Entry("Core").Replace("<Sha1>", $"<Sha256>{sha256}</Sha256><Sha1>", StringComparison.Ordinal);

        Assert.Equal(sha256, Assert.Single(WindowsImageCatalog.Parse(Xml(entry)).Value!).Hash);
    }

    [Theory]
    [InlineData("http://example.com/a.esd", "win.esd", Sha1)]
    [InlineData("http://dl.delivery.mp.microsoft.com.example.com/a.esd", "win.esd", Sha1)]
    [InlineData(Url, @"..\win.esd", Sha1)]
    [InlineData(Url, "win.exe", Sha1)]
    [InlineData(Url, "win.esd", "abc")]
    public void ParseDropsUntrustedEntries(string url, string name, string sha1)
    {
        var result = WindowsImageCatalog.Parse(Xml(Entry("Core", url, name, sha1)));

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task GetImagesAsyncUsesExpandExeFor24H2Cab()
    {
        var xmlText = $"<MCT><Files>{Entry("Professional")}</Files></MCT>";
        var runner = new FakeCatalogRunner(xmlText);
        using var http = new HttpClient(new FakeCatalogHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));
        var release = WindowsReleaseCatalog.FindById(WindowsReleaseCatalog.LoadEmbedded(), "win11-24h2")!;

        var result = await new WindowsImageCatalog(runner, http).GetImagesAsync(release);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(runner.Last);
        Assert.EndsWith("expand.exe", runner.Last!.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tar.exe", runner.Last.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-R", runner.Last.Arguments);
        Assert.Contains("-F:products.xml", runner.Last.Arguments);
        Assert.Single(result.Value!);
    }

    [Fact]
    public async Task GetImagesAsyncUsesOfficialCabForWindows10Version22H2()
    {
        var xmlText = $"<MCT><Files>{Entry("Professional")}</Files></MCT>";
        var runner = new FakeCatalogRunner(xmlText);
        Uri? requested = null;
        using var http = new HttpClient(new FakeCatalogHandler(req =>
        {
            requested = req.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        }));
        var release = WindowsReleaseCatalog.FindById(WindowsReleaseCatalog.LoadEmbedded(), "win10-22h2")!;

        var result = await new WindowsImageCatalog(runner, http).GetImagesAsync(release);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("https://go.microsoft.com/fwlink/?LinkId=841361", requested?.ToString());
        Assert.NotNull(runner.Last);
        Assert.Contains("-R", runner.Last!.Arguments);
        Assert.Contains("-F:products.xml", runner.Last.Arguments);
        Assert.Equal("ProfessionalN", WindowsImageCatalog.NormalizeEditionId("Windows 10 Pro N"));
        Assert.Equal("CoreN", WindowsImageCatalog.NormalizeEditionId("Windows 10 Home N"));
        Assert.Single(result.Value!);
    }

    [Fact]
    public async Task GetImagesAsyncDownloadsXmlDirectlyFor26H2WithoutProcess()
    {
        var xmlText = $"<MCT><Files>{Entry("Core")}</Files></MCT>";
        var runner = new FakeCatalogRunner(xmlText);
        using var http = new HttpClient(new FakeCatalogHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xmlText, Encoding.UTF8, "application/xml") }));
        var release = WindowsReleaseCatalog.FindById(WindowsReleaseCatalog.LoadEmbedded(), "win11-26h2")!;

        var result = await new WindowsImageCatalog(runner, http).GetImagesAsync(release);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Null(runner.Last);
        Assert.Single(result.Value!);
    }

    [Fact]
    public async Task GetImagesAsyncRejectsUntrustedCatalogUrl()
    {
        var runner = new FakeCatalogRunner("<MCT/>");
        using var http = new HttpClient(new FakeCatalogHandler(_ =>
            throw new InvalidOperationException("Não deveria baixar de domínio não confiável.")));
        var untrusted = new WindowsReleaseInfo
        {
            Id = "win11-99h2",
            OsFamily = "win11",
            Version = "99H2",
            DisplayName = "Fake",
            CatalogUrl = "https://example.com/products.xml",
            CatalogFormat = WindowsCatalogFormat.Xml,
        };

        var result = await new WindowsImageCatalog(runner, http).GetImagesAsync(untrusted);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public void NormalizeEditionIdAndSelectImageResolveEditionsAndRejectAmbiguity()
    {
        Assert.Equal("Professional", WindowsImageCatalog.NormalizeEditionId("Windows 11 Pro"));
        Assert.Equal("Core", WindowsImageCatalog.NormalizeEditionId("Home"));
        Assert.Equal("CoreSingleLanguage", WindowsImageCatalog.NormalizeEditionId("Home Single Language"));
        Assert.Equal("Education", WindowsImageCatalog.NormalizeEditionId("Windows 11 Education"));
        Assert.Equal("Enterprise", WindowsImageCatalog.NormalizeEditionId("Enterprise"));

        var first = new WindowsImage("a.esd", "pt-br", "x64", ["Professional", "Core"], 100, Sha1, new Uri(Url));
        var second = new WindowsImage("b.esd", "pt-br", "x64", ["Professional"], 100, Sha1, new Uri(Url + "2"));

        var single = WindowsImageCatalog.SelectImage([first], "pt-br", "x64", "Windows 11 Pro");
        Assert.True(single.IsSuccess, single.Message);
        Assert.Equal("a.esd", single.Value!.FileName);

        var missing = WindowsImageCatalog.SelectImage([first], "en-us", "x64", "Professional");
        Assert.Equal(OperationErrorCode.PackageNotFound, missing.ErrorCode);

        var ambiguous = WindowsImageCatalog.SelectImage([first, second], "pt-br", "x64", "Professional");
        Assert.Equal(OperationErrorCode.InvalidArgument, ambiguous.ErrorCode);
    }

    private sealed class FakeCatalogHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeCatalogRunner(string xmlContent) : IProcessRunner
    {
        public ProcessRunOptions? Last { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Last = options;
            var workDir = options.Arguments[^1];
            File.WriteAllText(Path.Combine(workDir, "products.xml"), xmlContent, Encoding.UTF8);
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false));
        }
    }
}
