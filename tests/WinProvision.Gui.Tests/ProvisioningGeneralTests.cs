using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningGeneralTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-general-ui-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory);

    [Fact]
    public void ChoicesArePersistedAndTurningThemOffRemovesTheSections()
    {
        var vm = Create();

        vm.ShowFileExtensions = vm.ShowHiddenFiles = vm.OpenExplorerToThisPc = true;
        vm.PowerPlanIndex = 2;
        vm.DnsIndex = 4;
        vm.EnableLongPaths = vm.AllowPowerShellScripts = true;

        var reopened = Create();
        Assert.True(reopened.ShowFileExtensions && reopened.ShowHiddenFiles && reopened.OpenExplorerToThisPc);
        Assert.Equal(PowerPlan.HighPerformance, reopened.SelectedProfile.Profile.System.PowerPlan);
        Assert.Equal(DnsPreset.Quad9, reopened.SelectedProfile.Profile.System.Dns!.Preset);
        Assert.True(reopened.EnableLongPaths && reopened.AllowPowerShellScripts);

        reopened.ShowFileExtensions = reopened.ShowHiddenFiles = reopened.OpenExplorerToThisPc = false;
        reopened.PowerPlanIndex = reopened.DnsIndex = 0;
        reopened.EnableLongPaths = reopened.AllowPowerShellScripts = false;
        Assert.Null(reopened.SelectedProfile.Profile.System.Explorer);
        Assert.Null(reopened.SelectedProfile.Profile.System.PowerPlan);
        Assert.Null(reopened.SelectedProfile.Profile.System.Dns);
        Assert.Null(reopened.SelectedProfile.Profile.System.LongPaths);
        Assert.Null(reopened.SelectedProfile.Profile.System.PowerShellExecutionPolicy);
    }

    [Fact]
    public void CustomDnsIsSavedOnlyWithValidAddresses()
    {
        var vm = Create();

        vm.DnsIndex = 5;
        vm.DnsPrimary = "10.0.0";
        Assert.True(vm.IsCustomDns);
        Assert.NotEmpty(vm.DnsWarning);
        Assert.Null(vm.SelectedProfile.Profile.System.Dns);
        // Outra edição continua sendo salva enquanto o endereço está incompleto.
        vm.ShowFileExtensions = true;
        Assert.True(Create().ShowFileExtensions);

        vm.DnsPrimary = "10.0.0.1";
        Assert.Empty(vm.DnsWarning);
        var reopened = Create();
        Assert.Equal(5, reopened.DnsIndex);
        Assert.Equal("10.0.0.1", reopened.DnsPrimary);
    }
}
