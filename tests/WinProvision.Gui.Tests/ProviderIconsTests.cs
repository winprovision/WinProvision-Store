using Xunit;
using WinProvision.Gui.Shared.Models;
using WinProvision.Orchestration;

namespace WinProvision.Gui.Tests;

public sealed class ProviderIconsTests
{
    [Theory]
    [InlineData(ProviderIds.WinGet, "brand.winget")]
    [InlineData(ProviderIds.MicrosoftStore, "brand.msstore")]
    [InlineData(ProviderIds.Chocolatey, "brand.chocolatey")]
    [InlineData(ProviderIds.WindowsPowerShell, "brand.powershell")]
    [InlineData(ProviderIcons.Windows, "brand.windows")]
    [InlineData(ProviderIcons.WindowsUpdate, "brand.windows-update")]
    [InlineData(ProviderIcons.Gpu, "hardware.gpu")]
    [InlineData(ProviderIds.PowerShell7, "brand.powershell")]
    public void EveryManagerHasItsStandardIconAndTheFileExists(string providerId, string file)
    {
        string? path = ProviderIcons.PathFor(providerId);
        Assert.Equal("icon:" + file, path);
    }

    [Fact]
    public void UnknownProvidersHaveNoIcon() => Assert.Null(ProviderIcons.PathFor("office"));

    [Theory]
    [InlineData(@"ARP\Machine\X64\{12345678-1234-1234-1234-1234567890AB}", ProviderIcons.Windows, "Windows")]
    [InlineData(@"MSIX\Microsoft.Example_1.0.0.0_x64__8wekyb3d8bbwe", ProviderIcons.Windows, "Windows")]
    [InlineData("Google.Chrome", ProviderIds.WinGet, "WinGet")]
    public void LocalWindowsPackagesUseWindowsSourceAndIcon(string packageId, string expectedProviderId, string expectedDisplayName)
    {
        var row = new PackageRow(new WinProvision.Contracts.Packages.PackageIdentity(ProviderIds.WinGet, packageId), "App", "1.0");
        Assert.Equal(expectedProviderId, row.Source.ProviderId);
        Assert.Equal(expectedDisplayName, row.Source.AsString_DisplayName);
        Assert.Equal(ProviderIds.WinGet, row.Identity.ProviderId);
    }
}

public sealed class ProviderOrderTests
{
    [Fact]
    public void ManagersAreSortedWinGetStorePowerShell5PowerShell7Chocolatey()
    {
        string[] ids = [ProviderIds.InstallerPackages, ProviderIds.Chocolatey, "office", ProviderIds.PowerShell7, ProviderIds.WinGet, ProviderIds.WindowsPowerShell, ProviderIds.MicrosoftStore];
        Assert.Equal(
            [ProviderIds.WinGet, ProviderIds.MicrosoftStore, ProviderIds.WindowsPowerShell, ProviderIds.PowerShell7, ProviderIds.Chocolatey, ProviderIds.InstallerPackages, "office"],
            ids.OrderBy(id => id, ProviderOrder.Instance));
    }
}
