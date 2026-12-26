using System.Text;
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
}
