// Casos portados de UniGetUI.Tests.PackageLinkTests — Copyright (c) 2025 Martí Climent — MIT License.
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Settings;
using WinProvision.Gui.Shared.Models;
using WinProvision.Platform.Settings;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class PackageLinkTests
{
    [Theory]
    [InlineData("winprovision://package?manager=winget&source=winget&id=Mozilla.Firefox")]
    [InlineData("WINPROVISION://Package/?ID=Mozilla.Firefox&manager=winget&source=winget&futuro=1#x")]
    [InlineData("winprovision:package?id=Mozilla%2EFirefox&manager=winget&source=winget")]
    public void ParsesAcceptedForms(string link) =>
        Assert.Equal(new PackageLink("Mozilla.Firefox", "winget", "winget", null), PackageLink.TryParse(link));

    [Theory]
    [InlineData("https://package?id=a")]
    [InlineData("winprovision://package")]
    [InlineData("winprovision://package?manager=winget")]
    [InlineData("winprovision://package?id=%20")]
    [InlineData("winprovision://outra?id=a")]
    [InlineData("winprovision://package?id=a&ID=b")]
    [InlineData("winprovision://package?id=a%0Ab")]
    [InlineData("winprovision://package?id=--override")]
    [InlineData("winprovision://package?id=a%22%20--force")]
    [InlineData("winprovision://package?id=a%27;calc")]
    [InlineData("winprovision://package?id=a&source=-x")]
    public void RefusesMalformedOrUnsafeLinks(string link) => Assert.Null(PackageLink.TryParse(link));

    [Fact]
    public void RefusesOversizedValuesAndLinks()
    {
        Assert.Null(PackageLink.TryParse("winprovision://package?id=" + new string('a', PackageLink.MaxValueLength + 1)));
        Assert.Null(PackageLink.TryParse("winprovision://package?id=a&x=" + new string('/', PackageLink.MaxLinkLength)));
    }

    [Fact]
    public void LinkOfARowComesBackAsTheSamePackage()
    {
        var link = PackageLink.For(new PackageRow(new PackageIdentity("choco", "7zip", "comunidade & cia"[..10]), "7-Zip & Ação", "1"));

        Assert.Equal(new PackageLink("7zip", "choco", "comunidade", "7-Zip & Ação"), PackageLink.TryParse(link));
    }

    [Fact]
    public void AProductCodeIsAValidId()
    {
        const string id = "{11111111-2222-3333-4444-555555555555}";
        var link = PackageLink.For(new PackageRow(new PackageIdentity("installer", id, "Empresa"), "App", "1"));

        Assert.Equal(id, PackageLink.TryParse(link)!.Id);
        Assert.Null(PackageLink.TryParse("winprovision://package?id=%7Bcalc%7D"));
    }

    [Fact]
    public void LocalProgramsHaveNoLink() =>
        Assert.Null(PackageLink.For(new PackageRow(new PackageIdentity("winget", @"ARP\Machine\X64\App"), "App", "1")));

    [Fact]
    public void FindInKeepsOnlyOneSafeLine()
    {
        Assert.Null(PackageLink.FindIn(["a.ubundle"]));
        Assert.Equal("winprovision://package?id=a", PackageLink.FindIn(["x", "winprovision://package?id=a"]));
        Assert.Null(PackageLink.TryParse(PackageLink.FindIn(["winprovision://package?id=a\nshow"])));
        Assert.NotNull(PackageLink.FindIn(["winprovision://" + new string('a', 5000)]));
    }

    [Fact]
    public void BackgroundApiIsOffByDefaultAndConfigurable()
    {
        Assert.False(new AppSettings().Interface.BackgroundApi);
        Assert.True(SettingCatalog.TryFind("interface.backgroundApi", out var definition));
        Assert.True(SettingCatalog.Apply(new AppSettings(), definition, "true").Value!.Interface.BackgroundApi);
    }
}
