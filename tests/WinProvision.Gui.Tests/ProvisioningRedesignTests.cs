using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Orchestration;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-719: contagem de alterações, escolhas de três estados, busca e tamanho estimado.</summary>
public sealed class ProvisioningRedesignTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wp-redesign-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private ProvisioningViewModel Create() => new(
        (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!), _directory,
        new ProvisioningLog(Path.Combine(_directory, "provisioning.log")));

    [Fact]
    public void AnUntouchedProfileAndAnswerFileHaveNoChanges()
    {
        var vm = Create();

        Assert.Equal(0, vm.Changes.Total);
        Assert.Equal(0, vm.WindowsChanges.Total);
        Assert.Equal("0 alterações", vm.Changes.ThemeText);
        Assert.Contains("0 alterações", vm.Cards[0].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void EachSectionCountsOnlyItsOwnChoices()
    {
        var vm = Create();

        vm.EnableLongPaths = true;
        vm.PowerPlanIndex = 2;
        vm.AutomaticTime = true;
        vm.RecommendedProfileAppsCommand.Execute(null);
        vm.WidgetsIndex = 2;
        vm.ShowFileExtensions = true;
        vm.SecondsIndex = 1;

        var changes = vm.Changes;
        Assert.Equal(2, changes.SystemDevelopment);
        Assert.Equal(1, changes.Computer);
        Assert.Equal(vm.SelectedProfile.Profile.System.RemovedApps!.Count, changes.WindowsSettings);
        Assert.Equal(1, changes.Taskbar);
        Assert.Equal(1, changes.Explorer);
        Assert.Equal(1, changes.AppearanceAdvanced);
        Assert.Equal(0, changes.Theme);
        Assert.Equal(3, changes.Personalization);

        vm.WidgetsIndex = 0;
        Assert.Equal("0 alterações", vm.Changes.TaskbarText);
    }

    [Fact]
    public void TheComputerNameCountsForTheProfileButNotForAConfigurationSection()
    {
        var vm = Create();

        vm.ComputerName = "PC-01";

        Assert.Equal(1, vm.Changes.System);
        Assert.Equal(0, vm.Changes.Computer);
        Assert.Equal("1 alteração", vm.ReviewCards[0].Badge);
        Assert.Contains("PC-01", vm.ReviewCards[0].Summary, StringComparison.Ordinal);
        Assert.Equal(1, vm.WindowsChanges.Essentials);
    }

    [Fact]
    public void TheAnswerFileCountsWhatDiffersFromTheStandardPreset()
    {
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Unattend.Disable8Dot3 = true;
        vm.Unattend.PreventDeviceEncryption = false;
        vm.Unattend.Express = vm.Unattend.ExpressModes.Single(m => m.Value is UnattendExpressSettings.EnableAll);

        var changes = vm.WindowsChanges;
        Assert.Equal(1, changes.Privacy);
        Assert.Equal(1, changes.Requirements);
        Assert.Equal(1, changes.Advanced);
        Assert.Contains(nameof(ProvisioningViewModel.WindowsChanges), changed);
    }

    [Fact]
    public void TransparencyHasThreeStates()
    {
        var vm = Create();
        Assert.Equal(0, vm.TransparencyIndex);

        vm.TransparencyIndex = 2;
        Assert.False(vm.SelectedProfile.Profile.Appearance.Theme!.EnableTransparency);
        Assert.Equal(1, vm.Changes.Theme);

        // O ComboBox passa por -1 ao ser montado.
        vm.TransparencyIndex = -1;
        Assert.Equal(2, vm.TransparencyIndex);

        vm.TransparencyIndex = 1;
        Assert.True(Create().SelectedProfile.Profile.Appearance.Theme!.EnableTransparency);

        vm.TransparencyIndex = 0;
        Assert.Equal(0, vm.Changes.Theme);
    }

    [Fact]
    public void SearchingBloatwareHidesWithoutUnchecking()
    {
        var vm = Create();
        var all = vm.ProfileApps.Count;
        vm.ProfileApps.Single(a => a.Id == "Copilot").IsChecked = true;

        vm.BloatwareSearch = "  copilot ";
        Assert.Contains(vm.FilteredProfileApps, a => a.Id == "Copilot");
        Assert.True(vm.FilteredProfileApps.Count < all);

        vm.BloatwareSearch = "nada com este nome";
        Assert.Empty(vm.FilteredProfileApps);
        Assert.Contains("Copilot", vm.SelectedProfile.Profile.System.RemovedApps!);

        vm.BloatwareSearch = "";
        Assert.Equal(all, vm.FilteredProfileApps.Count);
    }

    [Theory]
    [InlineData("Previsão do tempo", "previsao", true)]
    [InlineData("Câmera", "CAMERA", true)]
    [InlineData("Camera", "câm", true)]
    [InlineData("Mapas", "fotos", false)]
    public void TheSearchIgnoresCaseAndAccents(string label, string query, bool found) =>
        Assert.Equal(found, ProvisioningViewModel.Matches(label, query));

    [Fact]
    public void TheEstimateAddsTheRealFilesThatGoIntoTheMedia()
    {
        var kits = Path.Combine(_directory, "Kits");
        var winPe = Path.Combine(kits, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "amd64");
        Write(Path.Combine(winPe, "en-us", "winpe.wim"), 1000);
        Write(Path.Combine(winPe, "Media", "boot", "boot.sdi"), 200);
        Write(Path.Combine(winPe, "WinPE_OCs", "WinPE-WMI.cab"), 30);
        Write(Path.Combine(winPe, "WinPE_OCs", "en-us", "WinPE-WMI_en-us.cab"), 3);
        Write(Path.Combine(winPe, "WinPE_OCs", "pt-br", "WinPE-WMI_pt-br.cab"), 4);
        Write(Path.Combine(winPe, "WinPE_OCs", "pt-br", "lp.cab"), 50);
        var drivers = Path.Combine(_directory, "drivers");
        Write(Path.Combine(drivers, "a", "a.sys"), 10);
        var image = Path.Combine(_directory, "install.wim");
        Write(image, 5000);

        var plain = new WinPeMediaSizeInputs(kits, [], false, false, null, null, null, null, null);
        Assert.Equal(1200, WinPeMediaSizeEstimator.Estimate(plain));

        var full = plain with
        {
            OptionalComponents = ["WinPE-WMI"],
            PortugueseLanguagePack = true,
            InjectDrivers = true,
            DriversFolder = drivers,
            LocalImageFile = image,
            PackagesFolder = Path.Combine(_directory, "não existe"),
        };
        Assert.Equal(1200 + 30 + 3 + 4 + 50 + 20 + 5000, WinPeMediaSizeEstimator.Estimate(full));
    }

    [Fact]
    public void WithoutTheAdkThereIsNoEstimate()
    {
        var inputs = new WinPeMediaSizeInputs("", [], false, false, null, null, null, null, null);

        Assert.Null(WinPeMediaSizeEstimator.Estimate(inputs));
        Assert.Null(WinPeMediaSizeEstimator.Estimate(inputs with { KitsRoot = _directory }));
    }

    [Fact]
    public void TheEstimateAddsEveryPartOfASplitImage()
    {
        var kits = Path.Combine(_directory, "Kits");
        Write(Path.Combine(kits, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "amd64", "en-us", "winpe.wim"), 100);
        var first = Path.Combine(_directory, "install.swm");
        Write(first, 10);
        Write(Path.Combine(_directory, "install2.swm"), 20);
        Write(Path.Combine(_directory, "install3.swm"), 30);
        Write(Path.Combine(_directory, "outra2.swm"), 1000);

        var inputs = new WinPeMediaSizeInputs(kits, [], false, false, first, null, null, null, null);

        Assert.Equal(160, WinPeMediaSizeEstimator.Estimate(inputs));
    }

    [Fact]
    public async Task CheckingAgainRecountsTheEstimate()
    {
        var kits = Path.Combine(_directory, "Kits");
        var wim = Path.Combine(kits, "Assessment and Deployment Kit", "Windows Preinstallation Environment", "amd64", "en-us", "winpe.wim");
        Write(wim, 1000);
        var vm = Media(new WinPeEnvironmentStatus(WinPeEnvironmentHealth.Ready, kits,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true),
            WinPeRequiredVersions.AdkAndWinPeVersion));

        await vm.CheckAsync();
        var first = await EstimateAfter(vm, "");
        Write(wim, 5_000_000);
        await vm.CheckAsync();

        Assert.NotEqual(first, await EstimateAfter(vm, first));
    }

    [Fact]
    public void TheSectionSummaryOnlyMentionsOemWithAFolder()
    {
        var config = Media().Config;

        config.OemEnabled = true;
        config.OemSourceDirectory = "";
        Assert.DoesNotContain("$OEM$", config.AnswerSummary, StringComparison.Ordinal);

        config.OemSourceDirectory = _directory;
        Assert.Contains("$OEM$", config.AnswerSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCardsWarnWhenAChosenAppFolderLeavesTheTabsOut()
    {
        var hub = Hub();
        hub.Settings.EnableLongPaths = true;
        Assert.False(hub.HasAppFolderWarning);

        hub.WinPe.Config.BootstrapSourceDirectory = _directory;
        Assert.True(hub.HasAppFolderWarning);

        hub.Settings.EnableLongPaths = false;
        Assert.False(hub.HasAppFolderWarning);
    }

    [Fact]
    public void TheWindowsCardIsNotReadyWithoutAnAnswerFile()
    {
        var hub = Hub();
        Assert.Contains("Pronto", hub.WindowsStatus, StringComparison.Ordinal);

        hub.WinPe.Config.AnswerFileMode = hub.WinPe.Config.AnswerFileModes.Single(m => m.Value == WinPeAnswerFileMode.None);

        Assert.Equal("Sem arquivo de resposta", hub.WindowsStatus);
        Assert.Equal("", hub.WindowsDetail);
    }

    [Fact]
    public void AnEmptyCountdownShowsTheDefaultAndPlainPasswordsCount()
    {
        var config = Media().Config;
        config.SafetyCountdownSeconds = null;
        Assert.Contains("Contagem de 30 s", config.SafetySummary, StringComparison.Ordinal);

        var vm = Create();
        vm.Unattend.ObscurePasswords = false;
        Assert.Equal(1, vm.WindowsChanges.Essentials);
    }

    [Fact]
    public void TheReviewNamesOnlyWhatIsReallyChanged()
    {
        var vm = Create();
        vm.TransparencyIndex = 1;
        vm.TransparencyIndex = 0;

        Assert.DoesNotContain("Tema", vm.ReviewCards[1].Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("Papel de parede", vm.ReviewCards[1].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMediaViewKeepsTheStatusVisibleAndOneModeSelected()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features", "WinPe");
        var mediaView = File.ReadAllText(Path.Combine(root, "WinPeView.axaml"));
        var configView = File.ReadAllText(Path.Combine(root, "WinPeConfigView.axaml"));

        Assert.True(mediaView.IndexOf("{Binding StatusMessage}", StringComparison.Ordinal)
            > mediaView.IndexOf("<ScrollViewer Grid.Row=\"2\"", StringComparison.Ordinal));
        Assert.Contains("SelectionMode=\"AlwaysSelected\" ItemsSource=\"{Binding Config.ExecutionModes}\"", configView, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWinPePickersBelongToTheTabContainer()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Apps", "WinProvision.Gui", "Features");

        // Uma aba fora da tela não tem janela: um seletor ligado nela não abre.
        Assert.Contains("Attach(model.WinPe);", File.ReadAllText(Path.Combine(root, "Provisioning", "ProvisioningHubView.axaml.cs")), StringComparison.Ordinal);
        foreach (var view in new[] { "WinPeView.axaml.cs", "WinPeConfigView.axaml.cs" })
            Assert.DoesNotContain("PickOpenFile", File.ReadAllText(Path.Combine(root, "WinPe", view)), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePartitionMapFollowsSizesAndHidesForMbr()
    {
        var config = Media().Config;
        var changed = new List<string?>();
        config.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        config.SystemPartitionMb = 500;
        config.RecoveryPartitionMb = 1500;

        Assert.Equal("EFI · 500 MB", config.EfiPartitionText);
        Assert.Equal("WinRE · 1500 MB", config.RecoveryPartitionText);
        Assert.Contains(nameof(config.EfiPartitionText), changed);
        Assert.Contains(nameof(config.RecoveryPartitionText), changed);
        Assert.True(config.ShowPartitionMap);

        config.PartitionLayout = config.PartitionLayouts.First(c => c.Value == WinPePartitionLayout.Mbr);
        Assert.False(config.ShowPartitionMap);
    }

    private static WinPeViewModel Media(WinPeEnvironmentStatus? status = null) => new(
        new WinPeViewModelTests.FakeDetector(() => status ?? new WinPeEnvironmentStatus(WinPeEnvironmentHealth.Missing, null,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, false),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, false),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, false),
            WinPeRequiredVersions.AdkAndWinPeVersion)),
        new WinPeViewModelTests.FakeInstaller((_, _, _) => Task.FromResult(OperationResult.Ok())), action => action());

    private ProvisioningHubViewModel Hub() => new(
        Create(),
        new AppViewModel(new MultiProviderOrchestrator(new ProviderRegistry()), (_, _, _, _) => throw new NotSupportedException()),
        Media());

    // A conta roda fora da thread de quem chamou.
    private static async Task<string> EstimateAfter(WinPeViewModel vm, string previous)
    {
        for (var i = 0; i < 500 && (vm.EstimateText.Length == 0 || vm.EstimateText == previous); i++)
            await Task.Delay(10);
        return vm.EstimateText;
    }

    private static void Write(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
    }
}
