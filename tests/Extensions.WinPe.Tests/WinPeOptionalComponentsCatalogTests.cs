using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeOptionalComponentsCatalogTests
{
    [Fact]
    public void StorageWmiResolvesFullDependencyChainInOfficialOrder()
    {
        var result = WinPeOptionalComponentsCatalog.ResolveInstallOrder([WinPeOptionalComponentIds.StorageWmi]);

        Assert.True(result.IsSuccess, result.Message);
        var ids = result.Value!.Select(c => c.Id).ToList();
        Assert.Equal(
            [
                "WinPE-WMI",
                "WinPE-NetFX",
                "WinPE-Scripting",
                "WinPE-PowerShell",
                "WinPE-StorageWMI",
            ],
            ids);
    }

    [Fact]
    public void NetFxUsesExactOfficialCasing()
    {
        Assert.Equal("WinPE-NetFX", WinPeOptionalComponentIds.NetFx);
        Assert.True(WinPeOptionalComponentsCatalog.TryGet("WinPE-NetFX", out var component));
        Assert.NotNull(component);
        Assert.Equal("WinPE-NetFX", component.Id);
        Assert.Equal("WinPE-NetFX.cab", component.CabFileName);
    }

    [Fact]
    public void CatalogExcludesWifiAndFontSupportPackages()
    {
        Assert.DoesNotContain(WinPeOptionalComponentsCatalog.All, c => c.Id.Equals("WinPE-WiFi-Package", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(WinPeOptionalComponentsCatalog.All, c => c.Id.StartsWith("WinPE-FontSupport-", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AllDeclaredDependenciesExistInCatalog()
    {
        foreach (var component in WinPeOptionalComponentsCatalog.All)
        {
            foreach (var dependency in component.Dependencies)
                Assert.True(WinPeOptionalComponentsCatalog.IsKnown(dependency), $"Dependência ausente: {component.Id} -> {dependency}");
        }
    }

    [Fact]
    public void DefaultEnabledResolvesWithoutDuplicatesAndRespectsOrder()
    {
        var result = WinPeOptionalComponentsCatalog.ResolveInstallOrder(WinPeOptionalComponentIds.DefaultEnabled);

        Assert.True(result.IsSuccess, result.Message);
        var list = result.Value!;
        var indexById = list
            .Select((component, index) => (component.Id, index))
            .ToDictionary(x => x.Id, x => x.index, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(list.Count, indexById.Count);
        foreach (var component in list)
        {
            foreach (var dependency in component.Dependencies)
            {
                Assert.True(
                    indexById[dependency] < indexById[component.Id],
                    $"'{dependency}' deve aparecer antes de '{component.Id}'.");
            }
        }
    }

    [Fact]
    public void ResolveDeduplicatesCaseInsensitivelyAndIncludesTransitiveDependencies()
    {
        var result = WinPeOptionalComponentsCatalog.ResolveInstallOrder(
            ["winpe-hta", "WinPE-HTA", "winpe-scripting", "WinPE-DismCmdlets", "winpe-dismcmdlets"]);

        Assert.True(result.IsSuccess, result.Message);
        var ids = result.Value!.Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.True(ids.IndexOf(WinPeOptionalComponentIds.Scripting) < ids.IndexOf(WinPeOptionalComponentIds.Hta));
        Assert.True(ids.IndexOf(WinPeOptionalComponentIds.Wmi) < ids.IndexOf(WinPeOptionalComponentIds.NetFx));
        Assert.True(ids.IndexOf(WinPeOptionalComponentIds.NetFx) < ids.IndexOf(WinPeOptionalComponentIds.PowerShell));
        Assert.True(ids.IndexOf(WinPeOptionalComponentIds.PowerShell) < ids.IndexOf(WinPeOptionalComponentIds.DismCmdlets));
    }

    [Theory]
    [InlineData("WinPE-WiFi-Package")]
    [InlineData("WinPE-Inexistente")]
    [InlineData("")]
    public void ResolveFailsForUnknownOrExcludedComponents(string componentId)
    {
        var result = WinPeOptionalComponentsCatalog.ResolveInstallOrder([componentId]);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ResolveReturnsEmptyListForEmptySelection()
    {
        var result = WinPeOptionalComponentsCatalog.ResolveInstallOrder([]);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!);
    }
}
