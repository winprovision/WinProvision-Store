using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-353: tema, widgets, alinhamento e Explorador têm uma fonte só (perfil e autounattend.xml).</summary>
public sealed class ProvisioningSingleSourceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-single-source-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
        new ProvisioningLog(Path.Combine(_directory, "provisioning.log")));

    [Fact]
    public void EditingTheProfileUpdatesTheAnswerFilePlan()
    {
        var vm = Create();

        vm.IsThemeLight = true;
        vm.WidgetsVisible = false;
        vm.AlignmentIndex = 1;
        vm.ShowFileExtensions = vm.ShowHiddenFiles = vm.OpenExplorerToThisPc = true;
        vm.EnableLongPaths = true;

        var profile = vm.SelectedProfile.Profile;
        Assert.Equal(ThemeMode.Light, profile.Appearance.Theme!.AppsMode);
        Assert.False(profile.Appearance.Taskbar!.ShowWidgets);
        Assert.Equal(TaskbarAlignment.Left, profile.Appearance.Taskbar.Alignment);

        var look = vm.Unattend.Plan.Appearance;
        Assert.Equal(UnattendTheme.Light, look.Theme);
        Assert.True(look.DisableWidgets && look.LeftTaskbar && look.ShowFileExtensions && look.LaunchToThisPc);
        Assert.Equal(UnattendHiddenFiles.ShowHidden, look.HiddenFiles);
        Assert.Contains("EnableLongPaths", vm.Unattend.Plan.System.Tweaks);

        vm.ShowFileExtensions = false;
        vm.WidgetsVisible = true;
        Assert.False(vm.Unattend.Plan.Appearance.ShowFileExtensions);
        Assert.False(vm.Unattend.Plan.Appearance.DisableWidgets);
    }

    [Fact]
    public async Task SwitchingProfilesReloadsThePlan()
    {
        var vm = Create();
        vm.IsThemeDark = true;
        Assert.Equal(UnattendTheme.Dark, vm.Unattend.Plan.Appearance.Theme);

        vm.Prompt = (_, _, _) => Task.FromResult<string?>("Outro");
        await vm.NewProfileCommand.ExecuteAsync(null);

        Assert.Equal(UnattendTheme.Default, vm.Unattend.Plan.Appearance.Theme);
    }

    [Fact]
    public void LoadingAPresetBringsItsChoicesIntoTheProfile()
    {
        var vm = Create();
        vm.IsThemeDark = true;

        vm.Unattend.SelectedPreset = vm.Unattend.Presets.First(p => (string)p.Value == UnattendPresets.Clean);

        var profile = vm.SelectedProfile.Profile;
        Assert.True(profile.System.Explorer!.ShowFileExtensions);
        Assert.False(profile.Appearance.Taskbar!.ShowWidgets);
        Assert.Equal(TaskbarSearch.Icon, profile.Appearance.Taskbar.Search);
        Assert.Equal(ThemeMode.Dark, profile.Appearance.Theme!.AppsMode);
        Assert.True(vm.Unattend.Plan.Appearance.DisableWidgets);
        Assert.Equal(UnattendTheme.Dark, vm.Unattend.Plan.Appearance.Theme);
    }
}
