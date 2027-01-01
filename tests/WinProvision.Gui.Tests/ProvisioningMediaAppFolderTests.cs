using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Provisioning;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
using Xunit;

namespace WinProvision.Gui.Tests;

/// <summary>BLOCO-720: Gerar mídia leva sozinho o que está nas abas do Provisionamento.</summary>
public sealed class ProvisioningMediaAppFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wp-media-app-").FullName;
    private readonly MultiProviderOrchestrator _orchestrator = new(new ProviderRegistry());
    private readonly MediaClient _media = new();
    private int _downloads;
    private Func<OfflineRequest, string, OperationResult>? _package;
    private long _freeSpace = long.MaxValue;

    public void Dispose()
    {
        _orchestrator.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string NewFile(string name, string content = "x")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<ProvisioningHubViewModel> Hub(Func<OperationResult<string>>? official = null)
    {
        var ready = new WinPeEnvironmentStatus(WinPeEnvironmentHealth.Ready, _root,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true),
            WinPeRequiredVersions.AdkAndWinPeVersion);
        var winPe = new WinPeViewModel(new WinPeViewModelTests.FakeDetector(() => ready),
            new WinPeViewModelTests.FakeInstaller((_, _, _) => Task.FromResult(OperationResult.Ok())), action => action(),
            mediaClient: _media, temporaryDirectory: Path.Combine(_root, "temp"));
        var hub = new ProvisioningHubViewModel(
            new ProvisioningViewModel(
                (_, _, _) => throw new NotSupportedException(), new GitHubProfileClient(new HttpClient(), null!),
                Path.Combine(_root, "perfis"), new ProvisioningLog(Path.Combine(_root, "provisioning.log"))),
            new AppViewModel(_orchestrator, (_, _, _, _) => throw new NotSupportedException()),
            winPe,
            (_, _) =>
            {
                _downloads++;
                return Task.FromResult(official?.Invoke()
                    ?? OperationResults.Ok(NewFile("WinProvision.Store-9.9.9-x64.msi")));
            },
            (request, folder, _) => Task.FromResult(_package?.Invoke(request, folder) ?? Download(folder)),
            _ => _freeSpace);
        await winPe.CheckAsync();
        winPe.Config.OutputTarget = winPe.Config.OutputTargets.First(t => t.Value == WinPeOutputTarget.Iso);
        winPe.Config.IsoOutputPath = Path.Combine(_root, "midia.iso");
        winPe.Config.AnswerFileMode = winPe.Config.AnswerFileModes.Single(m => m.Value == WinPeAnswerFileMode.None);
        return hub;
    }

    private static async Task Generate(ProvisioningHubViewModel hub)
    {
        Assert.True(hub.WinPe.CanGenerate, string.Join(" ", hub.WinPe.ValidationErrors.Select(e => e.Message)));
        await hub.WinPe.GenerateMediaAsync();
    }

    [Fact]
    public async Task TheTabsGoIntoTheMediaWithTheOfficialInstaller()
    {
        var hub = await Hub();
        hub.Settings.EnableLongPaths = true;
        // O perfil da aba Programas não é o da mídia.
        await hub.App.OpenProfileAsync(NewFile("outro.json", """{"schemaVersion":3}"""));
        await hub.App.OpenCollectionAsync(NewFile("c.ubundle", Bundle));

        await Generate(hub);

        Assert.Equal(1, _downloads);
        Assert.Equal(["WinProvision.Store-9.9.9-x64.msi", "collection.ubundle", "profile.json"], _media.Files);
        Assert.Contains("longPaths", _media.Profile, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(_media.Folder), "a pasta temporária é apagada depois");
    }

    [Fact]
    public async Task ChangingTheTabsAndFilesDuringTheDownloadDoesNotChangeThisMedia()
    {
        var profiles = Directory.CreateDirectory(Path.Combine(_root, "perfis")).FullName;
        var profile = Path.Combine(profiles, "meu.json");
        File.WriteAllText(profile,
            """{"schemaVersion":3,"system":{"longPaths":true},"appearance":{"lockScreen":{"image":{"relativePath":"tela.png"}}}}""");
        var image = Path.Combine(profiles, "tela.png");
        File.WriteAllText(image, "imagem");
        var office = NewFile("meu.xml", "<Antes/>");
        var collection = NewFile("c.ubundle", Bundle);
        ProvisioningHubViewModel? hub = null;
        hub = await Hub(() =>
        {
            hub!.Settings.EnableLongPaths = false;
            hub.App.RemoveOfficeCommand.Execute(null);
            File.WriteAllText(office, "<Depois/>");
            File.WriteAllText(image, "outra");
            File.WriteAllText(collection, "{}");
            return OperationResults.Ok(NewFile("WinProvision.Store-9.9.9-x64.msi"));
        });
        hub.App.OfficePath = office;
        await hub.App.OpenCollectionAsync(collection);

        await Generate(hub);

        Assert.Contains("longPaths", _media.Profile, StringComparison.Ordinal);
        Assert.Equal("imagem", _media.Read("tela.png"));
        Assert.Equal("<Antes/>", _media.Read(ProvisioningMediaLayout.OfficeXmlFileName));
        Assert.Equal(Bundle, _media.Collection);
    }

    [Fact]
    public async Task ADependencyThatCannotBePreparedStopsTheMedia()
    {
        _package = (_, folder) =>
        {
            var dependencies = Directory.CreateDirectory(Path.Combine(folder, "Dependencies")).FullName;
            File.WriteAllText(Path.Combine(dependencies, "runtime.yaml"), "sem instalador");
            return Download(folder);
        };
        var hub = await OfflineHub();

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Contains("Uma dependência ficou de fora", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACollectionWithoutPackagesSaysSo()
    {
        var hub = await Hub();
        hub.OfflinePrograms = true;
        await hub.App.OpenCollectionAsync(NewFile("vazia.ubundle", """{"export_version":3,"packages":[]}"""));

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Equal(Localizer.T("The chosen collection has no package that can be downloaded."), hub.WinPe.ErrorMessage);
    }

    [Fact]
    public async Task TheChosenInstallerCanBeRemoved()
    {
        var hub = await Hub();
        Assert.False(hub.App.RemoveMsiCommand.CanExecute(null));
        hub.App.MsiPath = NewFile("WinProvision.Store-2.0.0-x64.msi");

        hub.App.RemoveMsiCommand.Execute(null);

        Assert.Null(hub.App.MsiPath);
        Assert.False(hub.App.HasMsi);
    }

    [Fact]
    public async Task OfficeAloneGoesWithTheChosenInstaller()
    {
        var hub = await Hub();
        hub.App.MsiPath = NewFile("WinProvision.Store-2.0.0-x64.msi");
        hub.App.OfficePath = NewFile("meu.xml", "<Configuration/>");
        Assert.True(hub.App.ExportOnlineCommand.CanExecute(null));

        await Generate(hub);

        Assert.Equal(0, _downloads);
        Assert.Equal(["WinProvision.Store-2.0.0-x64.msi", ProvisioningMediaLayout.OfficeXmlFileName], _media.Files);
    }

    [Fact]
    public async Task WithoutTheInstallerNothingIsGenerated()
    {
        var hub = await Hub(() => OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable, "sem rede."));
        hub.Settings.EnableLongPaths = true;

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Contains("sem rede.", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenTheReleaseCannotApplyTheFolderItAsksForTheMsi()
    {
        var hub = await Hub(() => OperationResults.Fail<string>(OperationErrorCode.NotSupported, "detalhe interno"));
        hub.Settings.EnableLongPaths = true;

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Contains("MSI", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("detalhe interno", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChosenAppFolderHasPriority()
    {
        var hub = await Hub();
        hub.Settings.EnableLongPaths = true;
        var chosen = Directory.CreateDirectory(Path.Combine(_root, "App")).FullName;
        File.WriteAllText(Path.Combine(chosen, "WinProvision.Store-2.0.0-x64.msi"), "x");
        hub.WinPe.Config.BootstrapSourceDirectory = chosen;

        await Generate(hub);

        Assert.Equal(0, _downloads);
        Assert.Equal(chosen, _media.Folder);
        Assert.True(Directory.Exists(chosen));
    }

    [Fact]
    public async Task WithNothingInTheTabsTheMediaHasNoAppFolder()
    {
        var hub = await Hub();

        await Generate(hub);

        Assert.Equal(0, _downloads);
        Assert.Equal(1, _media.Calls);
        Assert.Null(_media.Folder);
    }

    private const string Bundle =
        """{"export_version":3,"packages":[{"Id":"Fulano.App","ManagerName":"WinGet","Source":"winget"}]}""";

    private static OperationResult Download(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "app.exe"), "x");
        File.WriteAllText(Path.Combine(folder, "app.json"), """{"version":"1.0"}""");
        return OperationResult.Ok();
    }

    private async Task<ProvisioningHubViewModel> OfflineHub()
    {
        var hub = await Hub();
        hub.OfflinePrograms = true;
        await hub.App.OpenCollectionAsync(NewFile("c.ubundle", Bundle));
        return hub;
    }

    [Fact]
    public async Task OfflineCarriesTheDownloadedPackages()
    {
        var hub = await OfflineHub();

        await Generate(hub);

        Assert.Equal(["WinProvision.Store-9.9.9-x64.msi", "collection.zip"], _media.Files);
    }

    private void UseLocalImage(ProvisioningHubViewModel hub)
    {
        var config = hub.WinPe.Config;
        config.ImageSource = config.ImageSources.Single(s => s.Value == WinPeImageSource.LocalMedia);
        config.LocalImageSourcePath = NewFile("install.wim");
    }

    [Fact]
    public async Task OfflineWithALocalImageDoesNotRequireTheNetworkTest()
    {
        var hub = await OfflineHub();
        UseLocalImage(hub);
        hub.WinPe.Config.TestNetworkBeforeFormat = true;

        await Generate(hub);

        Assert.False(_media.Config!.Network.TestBeforeFormat);
        Assert.True(hub.SkipsNetworkTest);
        // A escolha da pessoa continua na tela, no JSON salvo e na mídia online.
        Assert.True(hub.WinPe.Config.TestNetworkBeforeFormat);
        Assert.True(hub.WinPe.Config.BuildSanitizedConfigForSave().Network.TestBeforeFormat);
        hub.OnlinePrograms = true;
        Assert.True(hub.WinPe.Config.BuildConfig().Network.TestBeforeFormat);
        Assert.False(hub.SkipsNetworkTest);
    }

    [Fact]
    public async Task OfflineKeepsTheNetworkTestWithAChosenAppFolder()
    {
        var hub = await OfflineHub();
        UseLocalImage(hub);
        hub.WinPe.Config.TestNetworkBeforeFormat = true;

        hub.WinPe.Config.BootstrapSourceDirectory = Path.Combine(_root, "App");

        Assert.True(hub.WinPe.Config.BuildConfig().Network.TestBeforeFormat);
        Assert.False(hub.SkipsNetworkTest);
    }

    [Fact]
    public async Task OfflineKeepsTheNetworkTestForADownloadedImageAndANetworkBackup()
    {
        var hub = await OfflineHub();
        var config = hub.WinPe.Config;

        Assert.True(config.BuildConfig().Network.TestBeforeFormat);
        Assert.True(hub.OfflineStillDownloadsImage);
        Assert.False(hub.SkipsNetworkTest);

        UseLocalImage(hub);
        config.FfuEnabled = true;
        config.FfuDestinationMode = config.FfuDestinationModes.Single(m => m.Value == WinPeFfuDestinationMode.NetworkShare);

        Assert.True(config.BuildConfig().Network.TestBeforeFormat);
        Assert.True(hub.OfflineStillNeedsNetworkBackup);
        Assert.False(hub.OfflineStillDownloadsImage);
        Assert.False(hub.SkipsNetworkTest);
    }

    [Fact]
    public async Task OfflineSaysTheOfficeStillNeedsInternet()
    {
        var hub = await OfflineHub();
        Assert.False(hub.OfflineStillDownloadsOffice);

        hub.App.OfficePath = NewFile("office.xml", "<Configuration/>");

        Assert.True(hub.OfflineStillDownloadsOffice);
    }

    [Fact]
    public async Task OnlineWithAnOfflineZipChosenCarriesOnlyTheList()
    {
        var hub = await Hub();
        var zip = Path.Combine(_root, "pacotes.zip");
        await new OfflinePackageBuilder((_, folder, _) => Task.FromResult(Download(folder)))
            .BuildAsync([new OfflineRequest("winget", "Fulano.App", "App")], zip);
        await hub.App.OpenCollectionAsync(zip);

        await Generate(hub);

        Assert.Equal(["WinProvision.Store-9.9.9-x64.msi", "collection.ubundle"], _media.Files);
        Assert.Contains("Fulano.App", _media.Collection, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APackageThatCannotBeDownloadedStopsTheMedia()
    {
        _package = (_, _) => OperationResult.Fail(OperationErrorCode.NetworkUnavailable, "sem rede.");
        var hub = await OfflineHub();

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Contains("Fulano.App", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("sem rede.", hub.WinPe.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutDiskSpaceNothingIsDownloaded()
    {
        var requested = 0;
        _package = (_, folder) => { requested++; return Download(folder); };
        _freeSpace = 0;
        var hub = await OfflineHub();

        await Generate(hub);

        Assert.Equal(0, requested);
        Assert.Equal(0, _media.Calls);
        Assert.NotEmpty(hub.WinPe.ErrorMessage);
    }

    [Fact]
    public async Task CancellingDuringTheDownloadGeneratesNothingAndLeavesNoFolder()
    {
        var hub = await OfflineHub();
        _package = (_, folder) => { hub.WinPe.CancelCommand.Execute(null); return Download(folder); };

        await Generate(hub);

        Assert.Equal(0, _media.Calls);
        Assert.Empty(hub.WinPe.ErrorMessage);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_root, "temp")));
    }

    [Fact]
    public async Task LeftoverFoldersAreDeletedUnlessAnotherGenerationHoldsThem()
    {
        var hub = await Hub();
        var temp = Path.Combine(_root, "temp");
        var old = Directory.CreateDirectory(Path.Combine(temp, "winpe-app-antiga")).FullName;
        var busy = Directory.CreateDirectory(Path.Combine(temp, "winpe-app-em-uso")).FullName;
        using var held = new FileStream(busy + ".lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        await Generate(hub);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(busy));
    }

    [Fact]
    public async Task TheScreenSaysTheProgramsTabProfileStaysOut()
    {
        var hub = await Hub();
        Assert.False(hub.HasProgramsProfileNotice);

        await hub.App.OpenProfileAsync(NewFile("outro.json", """{"schemaVersion":3}"""));

        Assert.True(hub.HasProgramsProfileNotice);
    }

    [Fact]
    public void TheCopyToTheAppFolderCanBeCancelled()
    {
        var request = new AppFolderExportRequest(Path.Combine(_root, "midia"), NewFile("WinProvision.Store-9.9.9-x64.msi"),
            OfficeXmlPath: NewFile("office.xml"));

        Assert.Throws<OperationCanceledException>(() => AppFolderExporter.Export(request, new CancellationToken(canceled: true)));
    }

    private sealed class MediaClient : IWinPeAutonomousMediaClient
    {
        public int Calls { get; private set; }

        public WinPeAutonomousConfig? Config { get; private set; }

        public string? Folder { get; private set; }

        public string[] Files { get; private set; } = [];

        public string Profile { get; private set; } = "";

        public string Collection { get; private set; } = "";

        private readonly Dictionary<string, string> _contents = [];

        public string Read(string file) => _contents.GetValueOrDefault(file, "");

        public Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
            WinPeAutonomousMediaGenerationRequest request, IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Config = request.Config;
            Folder = request.BootstrapSourceDirectory;
            if (Folder is not null)
            {
                Files = [.. Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
                foreach (var file in Files)
                    _contents[file] = File.ReadAllText(Path.Combine(Folder, file));
                var profile = Path.Combine(Folder, ProvisioningMediaLayout.ProfileFileName);
                Profile = File.Exists(profile) ? File.ReadAllText(profile) : "";
                var list = Path.Combine(Folder, ProvisioningMediaLayout.OnlineCollectionFileName);
                Collection = File.Exists(list) ? File.ReadAllText(list) : "";
            }

            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaGenerationResult()));
        }
    }
}
