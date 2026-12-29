using WinProvision.Contracts.Provisioning;
using Xunit;

namespace WinProvision.Core.Tests;

public sealed class ProvisioningContractsTests
{
    [Fact]
    public void MediaLayoutPathsMatchEcosystemContract()
    {
        Assert.Equal("WinProvision", ProvisioningMediaLayout.RootFolder);
        Assert.Equal(@"WinProvision\WinPE", ProvisioningMediaLayout.WinPeRelativeFolder);
        Assert.Equal(@"WinProvision\Unattend", ProvisioningMediaLayout.UnattendRelativeFolder);
        Assert.Equal(@"WinProvision\App", ProvisioningMediaLayout.AppRelativeFolder);

        Assert.Equal(@"WinProvision\WinPE\winpe-config.json", ProvisioningMediaLayout.WinPeConfigRelativePath);
        Assert.Equal(@"WinProvision\WinPE\winpe-manifest.json", ProvisioningMediaLayout.WinPeManifestRelativePath);
        Assert.Equal(@"WinProvision\WinPE\pe-ui-profile.json", ProvisioningMediaLayout.WinPeUiProfileRelativePath);
        Assert.Equal(@"WinProvision\Unattend\autounattend.xml", ProvisioningMediaLayout.AnswerFileRelativePath);
        Assert.Equal(@"WinProvision\App\collection.ubundle", ProvisioningMediaLayout.AppOnlineCollectionRelativePath);
        Assert.Equal(@"WinProvision\App\collection.zip", ProvisioningMediaLayout.AppOfflineCollectionRelativePath);
        Assert.Equal(@"WinProvision\App\office.xml", ProvisioningMediaLayout.AppOfficeXmlRelativePath);

        Assert.Equal(@"Windows\Panther\unattend.xml", ProvisioningMediaLayout.InstalledPantherAnswerFileRelativePath);
        Assert.Equal(@"WinProvision\App", ProvisioningMediaLayout.InstalledAppRelativeFolder);
        Assert.Equal(@"C:\ProgramData\WinProvision\App\result.json", ProvisioningMediaLayout.InstalledAppResultPath);
    }

    [Fact]
    public void AppCollectionResultDefaultsMatchSchemaV1()
    {
        var result = new AppCollectionResult();
        Assert.Equal(1, result.SchemaVersion);
        Assert.Empty(result.Items);

        Assert.True(AppCollectionItemStatus.IsValid(AppCollectionItemStatus.Installed));
        Assert.True(AppCollectionItemStatus.IsValid(AppCollectionItemStatus.Skipped));
        Assert.True(AppCollectionItemStatus.IsValid(AppCollectionItemStatus.Failed));
        Assert.False(AppCollectionItemStatus.IsValid("INSTALLED"));
        Assert.False(AppCollectionItemStatus.IsValid("unknown"));
        Assert.False(AppCollectionItemStatus.IsValid(null));
    }
}
