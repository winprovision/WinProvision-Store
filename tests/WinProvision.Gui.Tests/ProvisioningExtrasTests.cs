using WinProvision.Gui.Features.Provisioning;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

public sealed class ProvisioningExtrasTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wp-extras-" + Guid.NewGuid().ToString("N"));

    private ProvisioningViewModel Create() => new(
        (_, _, _) => Task.FromResult(new ProvisioningReport(false, [])),
        new ProvisioningPageTests.FakeGist(), _directory, new ProvisioningLog(Path.Combine(_directory, "provisioning.log")));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void TurningHiddenFilesOffAlsoClearsProtectedFiles()
    {
        var vm = Create();
        vm.ShowHiddenFiles = true;
        vm.ShowProtectedFiles = true;

        vm.ShowHiddenFiles = false;

        Assert.False(vm.ShowProtectedFiles);
        Assert.Null(vm.SelectedProfile.Profile.System.Explorer);
    }

    [Fact]
    public void EveryNewSetterNotifiesItsProperty()
    {
        var vm = Create();
        vm.ShowHiddenFiles = true;
        var raised = new HashSet<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ShowProtectedFiles = vm.EndTask = vm.RemoveStartPins = true;
        vm.DisableBing = vm.DisableCoreIsolation = true;
        vm.NumLockIndex = vm.CapsLockIndex = vm.ScrollLockIndex = 1;

        foreach (var name in (string[])
            [
                nameof(vm.ShowProtectedFiles), nameof(vm.EndTask), nameof(vm.RemoveStartPins),
                nameof(vm.DisableBing), nameof(vm.DisableCoreIsolation), nameof(vm.NumLockIndex), nameof(vm.CapsLockIndex),
                nameof(vm.ScrollLockIndex),
            ])
            Assert.Contains(name, raised);
    }

    [Fact]
    public void EmptyOrFalseChoicesAreNotCounted()
    {
        var vm = Create();
        var system = vm.SelectedProfile.Profile.System;
        var nothing = vm.SummarySystem;
        system.Keyboard = new();
        system.DisableBingResults = system.DisableCoreIsolation = false;
        Assert.Equal(nothing, vm.SummarySystem);
        system.Explorer = new() { ShowProtectedFiles = true };
        Assert.NotEqual(nothing, vm.SummarySystem);
        string Personalization() => string.Join(' ', vm.Readiness.Select(r => r.IsOk));
        var before = Personalization();
        vm.SelectedProfile.Profile.Appearance.StartMenu = new() { RemovePins = false };
        Assert.Equal(before, Personalization());
    }

    [Fact]
    public void TheNewSettingsAreSavedInTheProfileAndMirroredInTheAnswerFile()
    {
        var vm = Create();

        vm.EndTask = true;
        vm.RemoveStartPins = true;
        vm.DisableBing = true;
        vm.DisableCoreIsolation = true;
        vm.EffectModeIndex = 2;
        vm.CustomizeDesktopIcons = true;
        vm.NumLockIndex = 1;
        vm.StickyIndex = 1;

        var saved = ProvisioningProfileSerializer.Parse(File.ReadAllText(vm.SelectedProfile.Path)).Value!;
        Assert.True(saved.Appearance.Taskbar!.ShowEndTask);
        Assert.Empty(saved.Appearance.DesktopIcons!);
        Assert.Equal(VisualEffectsMode.BestPerformance, saved.Appearance.VisualEffects!.Mode);
        Assert.Equal(LockKeyState.On, saved.System.Keyboard!.NumLock);
        var plan = vm.Unattend.Plan;
        Assert.True(plan.Appearance.ShowEndTask);
        Assert.Equal(UnattendPinMode.RemoveAll, plan.Appearance.StartPins);
        Assert.True(plan.Appearance.DisableBingResults);
        Assert.True(plan.Appearance.CustomizeDesktopIcons);
        Assert.Equal(UnattendLockKey.On, plan.System.NumLock);
        Assert.Equal(UnattendStickyKeys.Disabled, plan.System.StickyKeys);
        Assert.True(plan.AccountsAndNetwork.DisableCoreIsolation);
    }

    [Fact]
    public void APresetBringsItsSettingsToTheProfile()
    {
        var vm = Create();

        vm.Unattend.SelectedPreset = vm.Unattend.Presets.First(p => (string)p.Value == UnattendPresets.Clean);

        Assert.True(vm.RemoveStartPins);
        Assert.True(vm.DisableBing);
    }
}
