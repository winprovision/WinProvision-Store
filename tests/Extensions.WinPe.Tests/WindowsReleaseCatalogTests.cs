using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WindowsReleaseCatalogTests
{
    [Fact]
    public void EmbeddedCatalogIsValidAndUses26H2AsDefaultForWindows11()
    {
        var doc = WindowsReleaseCatalog.LoadEmbedded();

        Assert.Equal(WindowsReleaseCatalogDocument.CurrentSchemaVersion, doc.SchemaVersion);
        Assert.True(WindowsReleaseCatalog.Validate(doc).IsSuccess);

        var defaultWin11 = WindowsReleaseCatalog.GetDefault(doc, WindowsReleaseCatalogDocument.Windows11Family);
        var defaultWin10 = WindowsReleaseCatalog.GetDefault(doc, WindowsReleaseCatalogDocument.Windows10Family);

        Assert.NotNull(defaultWin11);
        Assert.Equal("win11-26h2", defaultWin11!.Id);
        Assert.Equal("26H2", defaultWin11.Version);
        Assert.NotNull(defaultWin10);
        Assert.Equal("win10-22h2", defaultWin10!.Id);
        Assert.DoesNotContain("endOfServiceDate", WindowsReleaseCatalog.GetEmbeddedJson(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("downloadCenterId", WindowsReleaseCatalog.GetEmbeddedJson(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("https://download.microsoft.com/download/abc/products.xml", true)]
    [InlineData("https://go.microsoft.com/fwlink/?LinkId=841361", true)]
    [InlineData("http://download.microsoft.com/download/abc/products.xml", false)]
    [InlineData("https://user:pass@download.microsoft.com/download/abc/products.xml", false)]
    [InlineData("https://evil.example.com/products.xml", false)]
    [InlineData("https://download.microsoft.com.evil.com/products.xml", false)]
    public void IsTrustedCatalogUrlAllowsOnlyHttpsMicrosoftHosts(string url, bool expected)
    {
        Assert.Equal(expected, WindowsReleaseCatalog.IsTrustedCatalogUrl(url));
    }

    [Fact]
    public void ValidateRejectsDuplicateIdsAndMultipleDefaultsInSameFamily()
    {
        const string duplicateDefault = """
        {
          "schemaVersion": 1,
          "updatedAt": "2027-01-01",
          "releases": [
            { "id": "win11-a", "osFamily": "win11", "version": "26H2", "displayName": "Win11 26H2", "isDefault": true, "catalogUrl": "https://download.microsoft.com/a/products.xml", "catalogFormat": "xml" },
            { "id": "win11-b", "osFamily": "win11", "version": "25H2", "displayName": "Win11 25H2", "isDefault": true, "catalogUrl": "https://download.microsoft.com/b/products.xml", "catalogFormat": "xml" }
          ]
        }
        """;

        Assert.False(WindowsReleaseCatalog.TryParseAndValidate(duplicateDefault).IsSuccess);

        const string duplicateId = """
        {
          "schemaVersion": 1,
          "updatedAt": "2027-01-01",
          "releases": [
            { "id": "win11-a", "osFamily": "win11", "version": "26H2", "displayName": "Win11 26H2", "isDefault": true, "catalogUrl": "https://download.microsoft.com/a/products.xml", "catalogFormat": "xml" },
            { "id": "win11-a", "osFamily": "win11", "version": "25H2", "displayName": "Win11 25H2", "isDefault": false, "catalogUrl": "https://download.microsoft.com/b/products.xml", "catalogFormat": "xml" }
          ]
        }
        """;

        Assert.False(WindowsReleaseCatalog.TryParseAndValidate(duplicateId).IsSuccess);
    }

    [Fact]
    public void LoadFromMediaOrEmbeddedPrefersValidMediaSnapshotAndFallsBackWhenInvalid()
    {
        var temp = Directory.CreateTempSubdirectory("winpe-releases-test-").FullName;
        try
        {
            var winPeDir = Path.Combine(temp, "WinProvision", "WinPE");
            Directory.CreateDirectory(winPeDir);
            var snapshotPath = Path.Combine(winPeDir, "windows-releases.json");

            File.WriteAllText(snapshotPath, """
            {
              "schemaVersion": 1,
              "updatedAt": "2027-06-01",
              "releases": [
                { "id": "win11-27h2", "osFamily": "win11", "version": "27H2", "displayName": "Windows 11 27H2", "isDefault": true, "catalogUrl": "https://download.microsoft.com/x/products.xml", "catalogFormat": "xml" }
              ]
            }
            """);

            var fromMedia = WindowsReleaseCatalog.LoadFromMediaOrEmbedded(temp);
            Assert.Equal("win11-27h2", Assert.Single(fromMedia.Releases).Id);

            File.WriteAllText(snapshotPath, "{invalid");
            var fallback = WindowsReleaseCatalog.LoadFromMediaOrEmbedded(temp);
            Assert.Equal("win11-26h2", WindowsReleaseCatalog.GetDefault(fallback, "win11")!.Id);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
