using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Gui.Shell;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>A página única de Provisionamento com seletor único e cinco abas.</summary>
public sealed class ProvisioningHubTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-hub-").FullName;
    private readonly MultiProviderOrchestrator _orchestrator = new(new ProviderRegistry());

    private static readonly WinPeEnvironmentStatus Missing = new(
        WinPeEnvironmentHealth.Missing,
        null,
        new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, false),
        new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false),
        new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false),
        WinPeRequiredVersions.AdkAndWinPeVersion);

    public void Dispose()
    {
        _orchestrator.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private ProvisioningHubViewModel Create(WinPeViewModelTests.FakeDetector detector, UiLayoutStore? layoutStore = null) => new(
        new ProvisioningViewModel(
            (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
            new ProvisioningLog(Path.Combine(_directory, "provisioning.log"))),
        new AppViewModel(_orchestrator, (_, _, _, _) => throw new NotSupportedException()),
        new WinPeViewModel(detector, new WinPeViewModelTests.FakeInstaller((_, _, _) => Task.FromResult(OperationResult.Ok())), action => action()),
        layoutStore: layoutStore);

    [Fact]
    public async Task ItOpensOnWinPeAndChecksTheAdkOnWinPeAndMediaTabs()
    {
        var detector = new WinPeViewModelTests.FakeDetector(() => Missing);
        var hub = Create(detector);

        Assert.Equal(ProvisioningHubViewModel.WinPeTab, hub.SelectedTab);
        hub.OnEnter();
        await Idle(hub);
        Assert.Equal(1, detector.Calls);

        hub.SelectedTab = ProvisioningHubViewModel.AnswerFileTab;
        hub.SelectedTab = ProvisioningHubViewModel.SettingsTab;
        hub.SelectedTab = ProvisioningHubViewModel.ProgramsTab;
        Assert.Equal(1, detector.Calls);

        hub.SelectedTab = ProvisioningHubViewModel.MediaTab;
        await Idle(hub);
        Assert.Equal(2, detector.Calls);

        hub.OnEnter();
        await Idle(hub);
        Assert.Equal(3, detector.Calls);
    }

    // A verificação roda fora da thread de quem chamou.
    private static async Task Idle(ProvisioningHubViewModel hub)
    {
        for (var i = 0; hub.WinPe.IsBusy && i < 500; i++)
            await Task.Delay(10);
        Assert.False(hub.WinPe.IsBusy);
    }

    [Fact]
    public void ChangingTheAnswerFileRefreshesTheReview()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        var changed = new List<string?>();
        hub.Settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        hub.Settings.Unattend.PreventDeviceEncryption = !hub.Settings.Unattend.PreventDeviceEncryption;

        Assert.Contains(nameof(ProvisioningViewModel.ReviewCards), changed);
        Assert.Contains(nameof(ProvisioningViewModel.ReviewAlerts), changed);
        Assert.Contains(nameof(ProvisioningViewModel.HasReviewAlerts), changed);
    }

    [Fact]
    public void EditingFromTheMediaCardOpensTheTabAndKeepsTheStep()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        hub.Settings.GoToStep(ProvisioningViewModel.ApplyStep);

        hub.EditCommand.Execute("1");
        Assert.Equal(ProvisioningHubViewModel.AnswerFileTab, hub.SelectedTab);
        Assert.Equal(ProvisioningViewModel.ApplyStep, hub.Settings.StepIndex);

        hub.EditCommand.Execute("0");
        Assert.Equal(ProvisioningHubViewModel.WinPeTab, hub.SelectedTab);

        hub.EditCommand.Execute("2");
        Assert.Equal(ProvisioningHubViewModel.SettingsTab, hub.SelectedTab);

        hub.EditCommand.Execute("3");
        Assert.Equal(ProvisioningHubViewModel.ProgramsTab, hub.SelectedTab);
    }

    [Fact]
    public void TheTargetSelectorSynchronizesWinPeAndUnattendAndPersistsInUiLayout()
    {
        var layoutPath = Path.Combine(_directory, "ui-layout.json");
        var store = new UiLayoutStore(layoutPath);
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing), store);

        hub.Target.Version = hub.Target.Versions.Single(v => v.Id == "26H2");
        hub.Target.Edition = hub.Target.Editions.Single(e => e.UnattendId == "enterprise");

        Assert.Equal(WindowsRelease.Windows11Version26H2, hub.WinPe.Config.DownloadRelease.Value);
        Assert.Equal("Enterprise", hub.WinPe.Config.DownloadEditionId);
        Assert.Equal("Enterprise", hub.WinPe.Config.LocalEditionId);
        Assert.Equal("enterprise", hub.Settings.Unattend.Plan.General.Edition);

        // Recarrega o estado salvo do seletor.
        var reloaded = Create(new WinPeViewModelTests.FakeDetector(() => Missing), new UiLayoutStore(layoutPath));
        Assert.Equal("26H2", reloaded.Target.Version.Id);
        Assert.Equal("enterprise", reloaded.Target.Edition.UnattendId);
    }

    [Fact]
    public void TargetSelectorPreservesSpecialUnattendEditionModes()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        hub.Settings.Unattend.Edition = hub.Settings.Unattend.Editions.Single(e => Equals(e.Value, UnattendCatalogs.FirmwareEdition));

        hub.Target.Edition = hub.Target.Editions.Single(e => e.UnattendId == "education");

        Assert.Equal("Education", hub.WinPe.Config.DownloadEditionId);
        Assert.Equal(UnattendCatalogs.FirmwareEdition, hub.Settings.Unattend.Plan.General.Edition);
    }

    [Fact]
    public void OemIsControlledOnlyByWinPeAndReflectedInTheAnswerFile()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        Assert.False(hub.Settings.Unattend.UseOemFolder);

        hub.WinPe.Config.OemEnabled = true;
        hub.WinPe.Config.OemSourceDirectory = _directory;
        Assert.True(hub.Settings.Unattend.UseOemFolder);

        hub.WinPe.Config.OemEnabled = false;
        Assert.False(hub.Settings.Unattend.UseOemFolder);
    }

    [Fact]
    public async Task LoadingWinPeConfigUpdatesTheTargetSelector()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        var configPath = Path.Combine(_directory, "winpe-config.json");
        var loadedConfig = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.DownloadEsd,
                Download = new WinPeDownloadImageConfig
                {
                    Release = WindowsRelease.Windows11Version24H2,
                    EditionId = "Education",
                    Architecture = "x64",
                },
            },
        };
        await File.WriteAllTextAsync(configPath, WinProvision.Extensions.WinPe.WinPeConfigSerializer.SerializeConfig(loadedConfig));

        var ok = await hub.WinPe.LoadConfigFromPathAsync(configPath);

        Assert.True(ok);
        Assert.Equal("24H2", hub.Target.Version.Id);
        Assert.Equal("education", hub.Target.Edition.UnattendId);
    }

    [Fact]
    public void WinPeFollowsAnswerFileLocaleByDefault()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        Assert.True(hub.WinPe.Config.IsFollowingAnswerFileLanguage);

        hub.Settings.Unattend.Language = hub.Settings.Unattend.Languages.Single(l => Equals(l.Value, "en-US"));

        Assert.Equal("en-US", hub.WinPe.Config.LocaleLanguage);
        Assert.Equal("en-us", hub.WinPe.Config.DownloadLanguageCode);
    }

    [Fact]
    public void ProgramsTabDefaultsToSettingsProfileWithoutMismatchNotice()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));

        Assert.True(hub.App.IsUsingSettingsProfile);
        Assert.False(hub.HasProgramsProfileNotice);
        Assert.Contains(hub.Settings.SelectedProfile.Name, hub.App.ProfileText, StringComparison.Ordinal);

        hub.Settings.EnableLongPaths = true;
        Assert.True(hub.App.HasEffectiveProfile);
        Assert.True(hub.App.ApplyCommand.CanExecute(null));

        hub.App.SelectedProfileSource = hub.App.ProfileSources.Single(o => o.Value == AppProfileSource.None);
        Assert.False(hub.App.HasEffectiveProfile);
        Assert.False(hub.App.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public void ProgramsModeSummaryReflectsOnlineAndOfflineChoice()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));

        Assert.Equal("Online", hub.ProgramsModeText);
        hub.OfflinePrograms = true;
        Assert.Equal("Offline", hub.ProgramsModeText);
    }

    [Fact]
    public void SelectingWindows10Exposes22H2AndX86AndBlocksWinPeMediaForX86()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));

        hub.Target.OsFamily = hub.Target.OsFamilies.Single(f => f.Id == ProvisioningTargetViewModel.Windows10Family);

        Assert.True(hub.Target.IsWindows10);
        Assert.Equal(["22H2"], hub.Target.Versions.Select(v => v.Id));
        Assert.Equal(["x64", "x86"], hub.Target.Architectures.Select(a => a.Id));
        Assert.Equal(WindowsRelease.Windows10Version22H2, hub.WinPe.Config.DownloadRelease.Value);
        Assert.True(hub.Settings.IsWindows10Target);
        Assert.True(hub.Settings.Unattend.IsWindows10);
        Assert.False(hub.Target.IsUnsupportedMediaArchitecture);

        hub.Target.Architecture = hub.Target.Architectures.Single(a => a.Id == ProvisioningTargetViewModel.X86Architecture);
        Assert.True(hub.Target.IsUnsupportedMediaArchitecture);
        Assert.Equal(UnattendArchitecture.X86, hub.Settings.Unattend.Plan.General.Architecture);
        Assert.Contains(hub.WinPe.ValidationErrors, e => e.Code == "winpe.arch.unsupported");
        Assert.False(hub.WinPe.CanGenerate);
    }

    [Fact]
    public void SwitchingToWindows10HidesWin11OptionsWithoutDeletingProfileDataAndAdaptsPreview()
    {
        var hub = Create(new WinPeViewModelTests.FakeDetector(() => Missing));
        hub.Settings.ProfileTweaks.Single(t => t.Id == "DisableSmartAppControl").IsChecked = true;
        hub.Settings.ProfileApps.Single(a => a.Id == "Recall").IsChecked = true;
        hub.Settings.CustomizeDesktopIcons = true;
        hub.Settings.DesktopIconChoices.Single(i => i.Id == "Gallery").IsChecked = true;
        hub.Settings.AlignmentIndex = 2;
        hub.Settings.SearchIndex = 4;

        hub.Target.OsFamily = hub.Target.OsFamilies.Single(f => f.Id == ProvisioningTargetViewModel.Windows10Family);

        Assert.DoesNotContain(hub.Settings.FilteredProfileTweaks, t => t.Id == "DisableSmartAppControl");
        Assert.DoesNotContain(hub.Settings.FilteredProfileApps, a => a.Id == "Recall");
        Assert.DoesNotContain(hub.Settings.FilteredDesktopIconChoices, i => i.Id == "Gallery");

        // Dados salvos no perfil permanecem intactos.
        Assert.Contains("DisableSmartAppControl", hub.Settings.SelectedProfile.Profile.System.Tweaks!);
        Assert.Contains("Recall", hub.Settings.SelectedProfile.Profile.System.RemovedApps!);
        Assert.Contains("Gallery", hub.Settings.SelectedProfile.Profile.Appearance.DesktopIcons!);

        // Prévia adaptada ao Windows 10.
        Assert.Equal(0, hub.Settings.PreviewWindowCornerRadius.TopLeft);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Left, hub.Settings.TaskbarAlignmentPreview);
        Assert.False(hub.Settings.ShowPreviewWidgets);
        Assert.False(hub.Settings.IsSearchPill);
        Assert.True(hub.Settings.IsSearchBox);

        // XML gerado para Windows 10 omite LabConfig e BypassNRO.
        hub.Settings.Unattend.BypassRequirements = true;
        hub.Settings.Unattend.BypassNetwork = true;
        var xml = hub.Settings.Unattend.PreviewText();
        Assert.DoesNotContain("BypassTPMCheck", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("BypassNRO", xml, StringComparison.Ordinal);
    }
}
