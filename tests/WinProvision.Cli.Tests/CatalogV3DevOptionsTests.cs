using WinProvision.Cli.Runtime;
using WinProvision.Providers.WinProvisionCatalog.Catalog;
using Xunit;

namespace WinProvision.Cli.Tests;

public sealed class CatalogV3DevOptionsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"wp-catv3-dev-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

#if DEBUG
    [Fact]
    public void DebugBuildAcceptsLoopbackHttpUrlAndPublicKeyFile()
    {
        Directory.CreateDirectory(_tempRoot);
        var pubKeyPath = Path.Combine(_tempRoot, "dev-pub.pem");
        const string samplePem = """
            -----BEGIN PUBLIC KEY-----
            MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfr0foU8j/44F6U1BNxf/ZMYioqLm
            XWJfOJo1mWcvLNXz48gkmOvtSr0MPOvlpRAvbdwRtAZsvkyd6URgK8MV/A==
            -----END PUBLIC KEY-----
            """;
        File.WriteAllText(pubKeyPath, samplePem);

        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["WPN_CATALOG_DEV_BASEURL"] = "http://127.0.0.1:8080/v3/winget/",
            ["WPN_CATALOG_DEV_PUBKEY_FILE"] = pubKeyPath,
        };

        var options = CliComposition.CreateCatalogClientOptions(
            Path.Combine(_tempRoot, "cache"),
            name => env.GetValueOrDefault(name));

        Assert.Equal(new Uri("http://127.0.0.1:8080/v3/winget/"), options.BaseUrl);
        Assert.True(options.AllowDevelopmentLoopbackHttp);
        Assert.Equal(samplePem, options.DevelopmentPublicKeyPem);
    }

    [Theory]
    [InlineData("http://example.invalid/v3/winget/")]
    [InlineData("https://127.0.0.1:8080/v3/winget/")]
    [InlineData("file:///C:/catalog/")]
    public void DebugBuildRejectsNonLoopbackOrNonHttpDevBaseUrl(string candidateUrl)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["WPN_CATALOG_DEV_BASEURL"] = candidateUrl,
        };

        var options = CliComposition.CreateCatalogClientOptions(
            Path.Combine(_tempRoot, "cache"),
            name => env.GetValueOrDefault(name));

        Assert.Equal(CatalogClientOptions.DefaultBaseUrl, options.BaseUrl);
        Assert.False(options.AllowDevelopmentLoopbackHttp);
    }
#endif

    [Fact]
    public void DevelopmentOverridePropertiesExistOnlyInDebugBuilds()
    {
        var pubKeyProp = typeof(CatalogClientOptions).GetProperty("DevelopmentPublicKeyPem");
        var loopbackProp = typeof(CatalogClientOptions).GetProperty("AllowDevelopmentLoopbackHttp");

#if DEBUG
        Assert.NotNull(pubKeyProp);
        Assert.NotNull(loopbackProp);
#else
        Assert.Null(pubKeyProp);
        Assert.Null(loopbackProp);
#endif
    }
}
