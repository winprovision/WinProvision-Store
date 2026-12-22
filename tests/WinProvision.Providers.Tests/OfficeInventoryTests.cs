using Microsoft.Win32;
using WinProvision.Providers.Provisioning.Office;
using Xunit;

namespace WinProvision.Providers.Tests;

/// <summary>BLOCO-248: detecção do Office Click-to-Run sobre um registro em memória.</summary>
public sealed class OfficeInventoryTests
{
    private const string Key = @"SOFTWARE\Microsoft\Office\ClickToRun\Configuration";

    private static OfficeInstallation? Read(params (string Name, string Value)[] values)
    {
        var registry = new ProvisioningFakeRegistry();
        foreach (var (name, value) in values)
            registry.SetString(RegistryHive.LocalMachine, Key, name, value);
        registry.Writes.Clear();

        var result = new OfficeInventory(registry).Read();

        Assert.Empty(registry.Writes);
        return result;
    }

    [Fact]
    public void ListsEachProductWithVersionArchitectureLanguageAndExcludedApps()
    {
        var office = Read(
            ("ProductReleaseIds", "O365ProPlusRetail, VisioProRetail"),
            ("VersionToReport", "16.0.1.2"),
            ("Platform", "x86"),
            ("ClientCulture", "pt-br"),
            ("O365ProPlusRetail.ExcludedApps", "access,publisher"));

        var products = office!.Products;

        Assert.Equal(["O365ProPlusRetail", "VisioProRetail"], products.Select(p => p.ProductId));
        Assert.All(products, p => Assert.Equal(("16.0.1.2", "32", "pt-br"), (p.Version, p.Architecture, p.Language)));
        Assert.Equal(["access", "publisher"], products[0].ExcludedApps);
        Assert.Empty(products[1].ExcludedApps);
    }

    [Fact]
    public void UsesTheFallbackValuesForVersionAndLanguage()
    {
        var office = Read(
            ("ProductReleaseIds", "ProPlus2024Volume"),
            ("ClientVersionToReport", "16.0.9.9"),
            ("Platform", "x64"),
            ("ScenarioCulture", "en-us"));

        Assert.Equal(("16.0.9.9", "64", "en-us"), (office!.Version, office.Architecture, office.Language));
    }

    [Fact]
    public void NoProductIdsMeansNoOffice() => Assert.Null(Read(("VersionToReport", "16.0.1.2")));
}
