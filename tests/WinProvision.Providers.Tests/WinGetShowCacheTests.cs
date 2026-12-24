using Xunit;
using WinProvision.Core.Process;
using WinProvision.Engine.Base.Parsing;
using WinProvision.Providers.WinGet.Catalog;
using WinProvision.Providers.WinGet.Interop;
using WinProvision.Providers.WinGet.Inventory;

namespace WinProvision.Providers.Tests;

public sealed class WinGetShowCacheTests
{
    private static (WinGetCatalog Catalog, Func<int> Shows) Build(int exitCode = 0)
    {
        var shows = 0;
        var runner = new FakeProcessRunner(options =>
        {
            if (options.Arguments[0] == "show")
                shows++;
            return new ProcessRunResult(exitCode, "Found App [A.B]\nVersion: 2.0", string.Empty, TimedOut: false);
        });
        var files = new FakeWinGetFiles();
        files.ExistingFiles.Add(files.WinGetAlias);
        return (new WinGetCatalog(new WinGetClient(runner, new FakeToolLocator(), files)), () => shows);
    }

    [Fact]
    public async Task OneVersionIsQueriedOnce()
    {
        var (catalog, shows) = Build();

        Assert.True((await catalog.ShowAsync("A.B", "2.0")).IsSuccess);
        Assert.True((await catalog.ShowAsync("a.b", "2.0")).IsSuccess);
        Assert.Equal(1, shows());

        await catalog.ShowAsync("A.B", "1.0");
        Assert.Equal(2, shows());
    }

    [Fact]
    public async Task LatestVersionFailuresAndSourceChangesAreNeverServedFromMemory()
    {
        var (catalog, shows) = Build();
        await catalog.ShowAsync("A.B");
        await catalog.ShowAsync("A.B");
        Assert.Equal(2, shows());

        await catalog.ShowAsync("A.B", "2.0");
        await catalog.RemoveSourceAsync("privada");
        await catalog.ShowAsync("A.B", "2.0");
        Assert.Equal(4, shows());

        var (broken, attempts) = Build(exitCode: 1);
        await broken.ShowAsync("A.B", "2.0");
        await broken.ShowAsync("A.B", "2.0");
        Assert.Equal(2, attempts());
    }

    [Fact]
    public void ApproximateVersionKeepsItsSign()
    {
        var table = new ParsedTable(["Name", "Id", "Version", "Available", "Source"],
            [["SDK", "A.B", "< 1.0", "2.0", "winget"], ["App", "C.D", "1.0 x", "2.0", "winget"]]);

        Assert.Equal(["< 1.0", "1.0"], WinGetInventoryParser.ParseUpgrades(table).Select(p => p.InstalledVersion));
    }
}
