using WinProvision.Contracts.Packages;
using WinProvision.Orchestration;
using Xunit;

namespace WinProvision.Providers.Tests;

public sealed class PackageDeduplicationTests
{
    [Fact]
    public void DeduplicateInstalled_remove_duplicata_por_id_store_priorizando_winget()
    {
        var storePkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.MicrosoftStore, "9NKSQGP7F2NH"),
            "WhatsApp",
            "2.2508.2.0",
            "2.2509.1.0");
        var wingetPkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.WinGet, "9NKSQGP7F2NH", Source: "msstore"),
            "WhatsApp",
            "2.2508.2.0",
            "2.2509.1.0");

        var result = PackageDeduplication.DeduplicateInstalled([storePkg, wingetPkg]);

        var single = Assert.Single(result);
        Assert.Equal(ProviderIds.WinGet, single.Identity.ProviderId);
    }

    [Fact]
    public void DeduplicateInstalled_remove_duplicata_msix_vs_family_name()
    {
        var wingetPkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.WinGet, @"MSIX\5319275A.WhatsAppDesktop_2.2508.2.0_x64__cv1g1gvanyjgm"),
            "WhatsApp Desktop",
            "2.2508.2.0");
        var storePkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.MicrosoftStore, "5319275A.WhatsAppDesktop_cv1g1gvanyjgm"),
            "WhatsApp",
            "2.2508.2.0");

        var result = PackageDeduplication.DeduplicateInstalled([storePkg, wingetPkg]);

        var single = Assert.Single(result);
        Assert.Equal(ProviderIds.WinGet, single.Identity.ProviderId);
    }

    [Fact]
    public void DeduplicateInstalled_remove_duplicata_por_nome_entre_winget_e_store()
    {
        var wingetPkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.WinGet, "Microsoft.WindowsTerminal"),
            "Windows Terminal",
            "1.21.0");
        var storePkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.MicrosoftStore, "9N0DX20HK701"),
            "Windows Terminal",
            "1.21.0");

        var result = PackageDeduplication.DeduplicateInstalled([storePkg, wingetPkg]);

        var single = Assert.Single(result);
        Assert.Equal(ProviderIds.WinGet, single.Identity.ProviderId);
    }

    [Fact]
    public void DeduplicateInstalled_prefere_versao_conhecida_quando_winget_traz_unknown()
    {
        var wingetPkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.WinGet, "9N0DX20HK701", Source: "msstore"),
            "Windows Terminal",
            "1.21.0",
            "Unknown");
        var storePkg = new InstalledPackage(
            new PackageIdentity(ProviderIds.MicrosoftStore, "9N0DX20HK701"),
            "Windows Terminal",
            "1.21.0",
            "1.22.1");

        var result = PackageDeduplication.DeduplicateInstalled([wingetPkg, storePkg]);

        var single = Assert.Single(result);
        Assert.Equal(ProviderIds.MicrosoftStore, single.Identity.ProviderId);
        Assert.Equal("1.22.1", single.AvailableVersion);
    }

    [Fact]
    public void DeduplicateInstalled_nao_colapsa_pacotes_distintos_do_mesmo_provedor()
    {
        var a = new InstalledPackage(new PackageIdentity(ProviderIds.WinGet, "App.One"), "My App", "1.0");
        var b = new InstalledPackage(new PackageIdentity(ProviderIds.WinGet, "App.Two"), "My App", "2.0");

        var result = PackageDeduplication.DeduplicateInstalled([a, b]);

        Assert.Equal(2, result.Count);
    }
}
