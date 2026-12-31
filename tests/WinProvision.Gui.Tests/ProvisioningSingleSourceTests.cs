using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>Aparência e ajustes são só do perfil: o autounattend.xml fica com a instalação e o OOBE.</summary>
public sealed class ProvisioningSingleSourceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-single-source-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
        new ProvisioningLog(Path.Combine(_directory, "provisioning.log")));

    [Fact]
    public void EditingTheProfileDoesNotChangeTheAnswerFile()
    {
        var vm = Create();
        var plan = vm.Unattend.Plan;
        var before = vm.Unattend.PreviewText();

        vm.IsThemeLight = true;
        vm.WidgetsVisible = false;
        vm.ShowFileExtensions = true;
        vm.EnableLongPaths = true;
        vm.EndTask = true;
        vm.RemoveStartPins = true;
        vm.DisableBing = true;
        vm.DisableCoreIsolation = true;
        vm.NumLockIndex = 1;

        Assert.Same(plan, vm.Unattend.Plan);
        Assert.Equal(before, vm.Unattend.PreviewText());
        var saved = ProvisioningProfileSerializer.Parse(File.ReadAllText(vm.SelectedProfile.Path)).Value!;
        Assert.Equal(ThemeMode.Light, saved.Appearance.Theme!.AppsMode);
        Assert.True(saved.Appearance.Taskbar!.ShowEndTask);
        Assert.Equal(LockKeyState.On, saved.System.Keyboard!.NumLock);
        Assert.True(saved.System.DisableCoreIsolation);
    }

    [Fact]
    public void LoadingAPresetKeepsTheProfile()
    {
        var vm = Create();
        vm.IsThemeDark = true;
        vm.ComputerName = "PC-A";

        vm.Unattend.SelectedPreset = vm.Unattend.Presets.First(p => (string)p.Value == UnattendPresets.Corporate);

        Assert.Equal(ThemeMode.Dark, vm.SelectedProfile.Profile.Appearance.Theme!.AppsMode);
        Assert.Equal("PC-A", vm.ComputerName);
        Assert.Equal("PC-A", vm.Unattend.Plan.General.ComputerName);
    }
}
