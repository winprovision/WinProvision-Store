using System.IO.Compression;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Extensions.WinPe;
using WinProvision.Gui.Features.AppModule;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Features.WinPe;
using WinProvision.Gui.Shell;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>A página Provisionamento com cinco abas e seletor único de alvo. Cada aba reutiliza o modelo existente.</summary>
public sealed partial class ProvisioningHubViewModel : ObservableObject
{
    public const int WinPeTab = 0;
    public const int AnswerFileTab = 1;
    public const int SettingsTab = 2;
    public const int ProgramsTab = 3;
    public const int MediaTab = 4;

    private readonly Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult<string>>>? _officialInstaller;

    /// <summary>Folga mínima em disco para continuar baixando pacotes da mídia offline.</summary>
    private const long MinimumFreeBytes = 2L * 1024 * 1024 * 1024;

    private readonly OfflineDownload _offlineDownload;
    private readonly Func<string, long> _freeSpace;
    private readonly WindowsReleaseCatalogClient? _releaseCatalogClient;
    private readonly Action<Action> _dispatch;
    private bool _syncingTarget;

    public ProvisioningHubViewModel(ProvisioningViewModel settings, AppViewModel app, WinPeViewModel winPe,
        Func<IProgress<OperationProgress>?, CancellationToken, Task<OperationResult<string>>>? officialInstaller = null,
        OfflineDownload? offlineDownload = null,
        Func<string, long>? freeSpace = null,
        UiLayoutStore? layoutStore = null,
        WindowsReleaseCatalogClient? releaseCatalogClient = null,
        Action<Action>? dispatch = null)
    {
        _officialInstaller = officialInstaller;
        _offlineDownload = offlineDownload ?? app.DownloadForOfflineAsync;
        _freeSpace = freeSpace ?? (path => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace);
        _releaseCatalogClient = releaseCatalogClient;
        _dispatch = dispatch ?? (action => action());
        winPe.PrepareAppFolder = PrepareAppFolderAsync;
        winPe.GetWindowsReleasesCatalogJson = _releaseCatalogClient is not null
            ? _releaseCatalogClient.GetActiveCatalogJson
            : WindowsReleaseCatalog.GetEmbeddedJson;
        Settings = settings;
        App = app;
        WinPe = winPe;
        var initialCatalog = _releaseCatalogClient?.LoadCachedOrEmbedded() ?? WindowsReleaseCatalog.LoadEmbedded();
        WinPe.Config.ApplyCatalog(initialCatalog);
        Target = new ProvisioningTargetViewModel(layoutStore ?? UiLayoutStore.Current, initialCatalog);
        settings.OpenWindows = () => SelectedTab = AnswerFileTab;
        settings.Unattend.SelectorEdition = () => Target.Edition.UnattendId;

        app.SelectedProfileSource ??= app.ProfileSources[0];
        app.GetSettingsProfilePath = () => Settings.SaveSelectedProfile();
        app.GetSettingsProfileName = () => Settings.SelectedProfile.Name;
        app.HasSettingsProfileChanges = () => Settings.Changes.Total > 0;
        app.ProfileSourceChanged += RaiseCards;

        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ProvisioningViewModel.SelectedProfile) or nameof(ProvisioningViewModel.Changes))
                app.NotifySettingsProfileChanged();
        };

        Target.TargetChanged += SyncTargetToModules;
        winPe.ConfigLoaded += OnWinPeConfigLoaded;
        SyncTargetToModules();
        SyncOemToAnswerFile();
        SyncLocaleToWinPe();

        winPe.Config.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WinPeAutonomousConfigViewModel.OemEnabled)
                or nameof(WinPeAutonomousConfigViewModel.OemSourceDirectory))
                SyncOemToAnswerFile();

            if (e.PropertyName is nameof(WinPeAutonomousConfigViewModel.ExecutionMode)
                or nameof(WinPeAutonomousConfigViewModel.ImageSource))
            {
                OnPropertyChanged(nameof(ShowTargetImageChoice));
                OnPropertyChanged(nameof(ShowTargetChosenInWinPe));
            }

            if (e.PropertyName is nameof(WinPeAutonomousConfigViewModel.SelectedLanguageOption)
                or nameof(WinPeAutonomousConfigViewModel.SelectedKeyboardOption))
                SyncLocaleToWinPe();

            if (e.PropertyName is nameof(WinPeAutonomousConfigViewModel.BootstrapSourceDirectory)
                or nameof(WinPeAutonomousConfigViewModel.AnswerFileMode)
                or nameof(WinPeAutonomousConfigViewModel.ImageSource)
                or nameof(WinPeAutonomousConfigViewModel.FfuEnabled)
                or nameof(WinPeAutonomousConfigViewModel.FfuDestinationMode)
                or nameof(WinPeAutonomousConfigViewModel.ExecutionMode)
                or nameof(WinPeAutonomousConfigViewModel.WipeScope)
                or nameof(WinPeAutonomousConfigViewModel.OemEnabled)
                or nameof(WinPeAutonomousConfigViewModel.OemSourceDirectory))
                RaiseCards();
        };

        winPe.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WinPeViewModel.HasValidationErrors))
            {
                OnPropertyChanged(nameof(HasMediaPending));
                OnPropertyChanged(nameof(MediaPendingText));
            }

            if (e.PropertyName is nameof(WinPeViewModel.IsReady) or nameof(WinPeViewModel.HealthText))
                RaiseCards();
        };

        var previousPlanLoaded = settings.Unattend.PlanLoaded;
        settings.Unattend.PlanLoaded = plan =>
        {
            previousPlanLoaded?.Invoke(plan);
            SyncOemToAnswerFile();
            SyncLocaleToWinPe();
            if (!_syncingTarget)
                SyncTargetToUnattendEditionIfConcrete();
        };

        settings.Unattend.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(UnattendViewModel.Language) or nameof(UnattendViewModel.Keyboard))
                SyncLocaleToWinPe();
        };
    }

    public ProvisioningTargetViewModel Target { get; }

    /// <summary>
    /// Versão e edição do seletor. No interativo o WinPE pergunta as duas; só a imagem incluída
    /// na mídia precisa delas aqui, para saber o que baixar.
    /// </summary>
    public bool ShowTargetImageChoice => !WinPe.Config.IsInteractiveMode || WinPe.Config.IsIncludeOfficialImage;

    public bool ShowTargetChosenInWinPe => !ShowTargetImageChoice;

    /// <summary>Perfil (aba Configurações) e arquivo de resposta (aba Arquivo de Resposta).</summary>
    public ProvisioningViewModel Settings { get; }

    public AppViewModel App { get; }

    public WinPeViewModel WinPe { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWinPeTab), nameof(IsAnswerFileTab), nameof(IsSettingsTab), nameof(IsMediaTab))]
    private int _selectedTab = WinPeTab;

    // ---- Ações da aba atual, ao lado das abas ----

    public bool IsWinPeTab => SelectedTab == WinPeTab;

    public bool IsAnswerFileTab => SelectedTab == AnswerFileTab;

    public bool IsSettingsTab => SelectedTab == SettingsTab;

    public bool IsMediaTab => SelectedTab == MediaTab;

    public bool HasMediaPending => WinPe.HasValidationErrors;

    public string MediaPendingText => string.Format(Localizer.T("Pending items: {0}"), WinPe.ValidationErrors.Count);

    private void SyncTargetToModules()
    {
        if (_syncingTarget)
            return;

        _syncingTarget = true;
        try
        {
            var isWin10 = Target.IsWindows10;
            var release = Target.SelectedRelease;
            if (WinPe.Config.WindowsReleases.FirstOrDefault(r => string.Equals(r.Value.Id, release.Id, StringComparison.OrdinalIgnoreCase)) is { } matchedRelease)
                WinPe.Config.DownloadRelease = matchedRelease;
            else
                WinPe.Config.DownloadRelease = new(release, release.DisplayName);

            WinPe.Config.DownloadEditionId = Target.Edition.WinPeId;
            WinPe.Config.LocalEditionId = Target.Edition.WinPeId;
            WinPe.Config.DownloadArchitecture = ProvisioningTargetViewModel.X64Architecture;

            Settings.IsWindows10Target = isWin10;
            Settings.Unattend.IsWindows10 = isWin10;

            SyncTargetToUnattendEditionIfConcrete();

            var arch = Target.SelectedUnattendArchitecture;
            if (Settings.Unattend.Architectures.FirstOrDefault(a => Equals(a.Value, arch)) is { } matchedArch)
                Settings.Unattend.Architecture = matchedArch;
        }
        finally
        {
            _syncingTarget = false;
        }

        WinPe.Revalidate();
        RaiseCards();
    }

    private void SyncTargetToUnattendEditionIfConcrete()
    {
        var currentEdition = Settings.Unattend.Plan.General.Edition;
        if (currentEdition is UnattendCatalogs.InteractiveEdition or UnattendCatalogs.FirmwareEdition)
            return;

        if (Settings.Unattend.Editions.FirstOrDefault(e => string.Equals(e.Value as string, Target.Edition.UnattendId, StringComparison.OrdinalIgnoreCase)) is { } matchedEdition)
            Settings.Unattend.Edition = matchedEdition;
    }

    private void OnWinPeConfigLoaded(WinPeAutonomousConfig config)
    {
        _syncingTarget = true;
        try
        {
            Target.ApplyFromWinPeConfig(config);
            var isWin10 = Target.IsWindows10;
            WinPe.Config.DownloadArchitecture = ProvisioningTargetViewModel.X64Architecture;
            Settings.IsWindows10Target = isWin10;
            Settings.Unattend.IsWindows10 = isWin10;
            SyncTargetToUnattendEditionIfConcrete();
            var arch = Target.SelectedUnattendArchitecture;
            if (Settings.Unattend.Architectures.FirstOrDefault(a => Equals(a.Value, arch)) is { } matchedArch)
                Settings.Unattend.Architecture = matchedArch;
            SyncOemToAnswerFile();
        }
        finally
        {
            _syncingTarget = false;
        }

        WinPe.Revalidate();
        RaiseCards();
    }

    private void SyncOemToAnswerFile() =>
        Settings.Unattend.UseOemFolder = WinPe.Config.OemEnabled && !string.IsNullOrWhiteSpace(WinPe.Config.OemSourceDirectory);

    private void SyncLocaleToWinPe() =>
        WinPe.Config.SyncLocaleFromAnswerFile(
            Settings.Unattend.Plan.General.DisplayLanguage,
            Settings.Unattend.Plan.General.Keyboards.FirstOrDefault());

    /// <summary>Como os programas vão na mídia. Online é o padrão; a escolha não é guardada entre aberturas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnlinePrograms))]
    private bool _offlinePrograms;

    public bool OnlinePrograms
    {
        get => !OfflinePrograms;
        set => OfflinePrograms = !value;
    }

    partial void OnOfflineProgramsChanged(bool value)
    {
        WinPe.Config.OfflinePrograms = value;
        RaiseCards();
    }

    // ---- O que a mídia offline dispensa ou ainda precisa de rede ----

    public bool SkipsNetworkTest => OfflinePrograms && (WinPe.Config.IsLocalImage || WinPe.Config.IsIncludeOfficialImage) && !HasNetworkBackup
        && string.IsNullOrWhiteSpace(WinPe.Config.BootstrapSourceDirectory);

    public bool OfflineStillDownloadsImage => OfflinePrograms && WinPe.Config.IsDownloadImage;

    public bool OfflineStillNeedsNetworkBackup => OfflinePrograms && HasNetworkBackup;

    /// <summary>A pasta App escolhida à mão vai como está: o Office das abas não entra nela.</summary>
    public bool OfflineStillDownloadsOffice => OfflinePrograms && App.HasOffice
        && string.IsNullOrWhiteSpace(WinPe.Config.BootstrapSourceDirectory);

    private bool HasNetworkBackup => WinPe.Config is { FfuEnabled: true, IsFfuNetworkShare: true };

    // ---- Os quatro cartões de Gerar mídia ----

    public string WinPeStatus =>
        $"{WinPe.Config.ExecutionMode.Label} · {Status(WinPe.IsReady)}";

    public string WinPeDetail => string.Join(" · ",
        new[]
        {
            WinPe.Config.ImageSource.Label,
            WinPe.Config.WipeScope.Label,
        }.Where(s => !string.IsNullOrEmpty(s)));

    public string SettingsStatus =>
        $"{ChangeText.Of(Settings.Changes.Total)} · {Status(Settings.Readiness[1].IsOk)}";

    public string ProgramsStatus => App.ProgramsSummary;

    public string ProgramsModeText => Localizer.T(OfflinePrograms ? "Offline" : "Online");

    public string WindowsStatus => WinPe.Config.HasAnswerFile
        ? $"{Settings.Unattend.Plan.OutputOptions.FileName} · {Status(Settings.Readiness[0].IsOk)}"
        : Localizer.T("No answer file");

    public bool WinPeHasErrors => !WinPe.IsReady;

    public bool WindowsHasErrors => WinPe.Config.HasAnswerFile && !Settings.Readiness[0].IsOk;

    public bool SettingsHasErrors => !Settings.Readiness[1].IsOk;

    public string WindowsDetail => WinPe.Config.HasAnswerFile ? Settings.InstallationSummary : "";

    /// <summary>A pasta App escolhida à mão vai no lugar do que está nas abas.</summary>
    public bool HasAppFolderWarning =>
        HasSomethingToTake && !string.IsNullOrWhiteSpace(WinPe.Config.BootstrapSourceDirectory);

    /// <summary>O perfil escolhido na aba Programas não é o que a mídia leva.</summary>
    public bool HasProgramsProfileNotice => App.IsCustomProfileSource
        && App.ProfilePath is { } path
        && !path.Equals(Settings.SelectedProfile.Path, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrWhiteSpace(WinPe.Config.BootstrapSourceDirectory);

    private bool HasSomethingToTake => App.HasCollection || App.HasOffice || Settings.Changes.Total > 0;

    /// <summary>
    /// BLOCO-720: Gerar mídia leva sozinho o perfil aberto em Configurações e a coleção e o <c>office.xml</c> da aba
    /// Programas, com o MSI escolhido ou o da release oficial desta versão. Online, a mídia leva a lista de pacotes e o
    /// Windows novo os baixa; offline, leva o ZIP com os instaladores.
    /// </summary>
    private async Task<OperationResult<string?>> PrepareAppFolderAsync(string directory,
        IProgress<OperationProgress> progress, CancellationToken cancellationToken)
    {
        if (!HasSomethingToTake)
            return OperationResults.Ok<string?>(null);

        // O que vem das abas é copiado antes do primeiro download: editar uma aba ou um arquivo enquanto ele dura não
        // altera esta mídia.
        var offline = OfflinePrograms;
        var office = App.TakeOffice(Path.Combine(directory, "abas"));
        if (!office.IsSuccess)
            return Fail(office.ErrorCode, office.Message ?? "");
        var snapshot = Path.Combine(directory, "abas");
        var collection = App.TakeCollection(snapshot);
        PortableProfile? profile = null;
        if (Settings.Changes.Total > 0)
        {
            if (Settings.SaveSelectedProfile() is not { } profilePath)
                return Fail(OperationErrorCode.InvalidArgument, Settings.StatusMessage);
            var read = await ProfileFolder.ReadAsync(profilePath, cancellationToken);
            if (!read.IsSuccess)
                return Fail(read.ErrorCode, read.Message ?? "");
            ProfileFolder.Copy(read.Value!, snapshot);
            profile = read.Value! with { ProfilePath = Path.Combine(snapshot, LocalProfileSource.FileName) };
        }

        var officeFiles = new List<string>();
        foreach (var (source, name) in office.Value!.Zip(ProvisioningMediaLayout.OfficeXmlFileNames))
            officeFiles.Add(await CopyAsync(source, Path.Combine(snapshot, name), cancellationToken));

        string? onlinePath = null, zipPath = null, bundlePath = null;
        if (collection is not null)
        {
            var isZip = AppViewModel.IsOfflinePackage(collection);
            if (isZip && offline)
            {
                // Direto no lugar final: um ZIP de gigabytes não é copiado duas vezes.
                zipPath = await CopyAsync(collection, Path.Combine(AppFolderExporter.ResolveAppDirectory(directory),
                    ProvisioningMediaLayout.OfflineCollectionFileName), cancellationToken);
            }
            else if (isZip)
            {
                var list = await ListFromZipAsync(collection, snapshot, cancellationToken);
                if (!list.IsSuccess)
                    return Fail(list.ErrorCode, list.Message ?? "");
                onlinePath = list.Value;
            }
            else
            {
                bundlePath = await CopyAsync(collection, Path.Combine(snapshot, Path.GetFileName(collection)), cancellationToken);
                if (!offline)
                    onlinePath = bundlePath;
            }
        }

        var msi = App.MsiPath;
        if (msi is null)
        {
            if (_officialInstaller is null)
                return Fail(OperationErrorCode.PackageNotFound, Localizer.T("Choose the MSI installer under Exports and generate again."));

            progress.Report(new OperationProgress("installer", null, Localizer.T("Downloading the official WinProvision installer...")));
            var official = await _officialInstaller(progress, cancellationToken);
            if (!official.IsSuccess)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Fail(official.ErrorCode, official.ErrorCode == OperationErrorCode.NotSupported
                    ? Localizer.T("The official release of this version cannot apply the App folder on the new Windows. Choose the MSI installer under Exports and generate again.")
                    : string.Format(
                        Localizer.T("Could not get the MSI of the official release of this version: {0} Choose the MSI installer under Exports and generate again."),
                        official.Message));
            }

            msi = official.Value!;
        }

        // Antes de baixar pacotes: um MSI com outro nome seria recusado só no fim.
        if (!ProvisioningMediaLayout.IsInstallerFileName(msi))
            return Fail(OperationErrorCode.InvalidArgument, string.Format(Localizer.T("The installer must be named {0}."),
                ProvisioningMediaLayout.InstallerSearchPattern));

        if (offline && bundlePath is not null)
        {
            var built = await BuildOfflineAsync(bundlePath, directory, progress, cancellationToken);
            if (!built.IsSuccess)
                return Fail(built.ErrorCode, built.Message ?? "");
            zipPath = built.Value;
        }

        progress.Report(new OperationProgress("app", null, Localizer.T("Preparing the App folder for the media...")));
        var exported = await Task.Run(() => AppFolderExporter.Export(new AppFolderExportRequest(
            directory, msi,
            OnlineBundlePath: onlinePath,
            OfflineZipPath: zipPath,
            OfficeXmlPath: officeFiles.FirstOrDefault(),
            SecondOfficeXmlPath: officeFiles.ElementAtOrDefault(1),
            ProfilePath: profile?.ProfilePath,
            ProfileImages: profile?.Images), cancellationToken), cancellationToken);
        return exported.Value is { } value
            ? OperationResults.Ok<string?>(value.AppDirectory)
            : Fail(exported.ErrorCode, exported.Message ?? "");
    }

    private static async Task<string> CopyAsync(string source, string destination, CancellationToken cancellationToken)
    {
        // A coleção do app já é gravada no lugar: copiar sobre si mesma apagaria o arquivo.
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            return destination;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = File.OpenRead(source);
        await using var output = File.Create(destination);
        await input.CopyToAsync(output, cancellationToken);
        return destination;
    }

    /// <summary>Baixa os pacotes e monta o ZIP já no lugar dele na pasta App; um pacote que não baixa impede a mídia.</summary>
    private async Task<OperationResult<string>> BuildOfflineAsync(string collection, string directory,
        IProgress<OperationProgress> progress, CancellationToken cancellationToken)
    {
        if (await App.ReadBundleAsync(collection) is not { } bundle)
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument, App.StatusMessage);

        var requests = AppViewModel.OfflineRequests(bundle);
        if (requests.Count == 0)
            return OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
                Localizer.T("The chosen collection has no package that can be downloaded."));
        var zipPath = Path.Combine(AppFolderExporter.ResolveAppDirectory(directory), ProvisioningMediaLayout.OfflineCollectionFileName);
        var temporary = Path.GetTempPath();
        var noSpace = Localizer.T("There is not enough free disk space to build the offline package.");
        long downloaded = 0;
        var done = 0;
        var outOfSpace = false;
        var builder = new OfflinePackageBuilder(async (request, folder, token) =>
        {
            // Downloads ficam na pasta temporária; o ZIP, depois, ocupa o mesmo tanto no destino.
            if (outOfSpace || _freeSpace(temporary) < MinimumFreeBytes || _freeSpace(directory) < downloaded + MinimumFreeBytes)
            {
                outOfSpace = true;
                return OperationResult.Fail(OperationErrorCode.Unknown, noSpace);
            }

            done++;
            progress.Report(new OperationProgress("offline", (done - 1) * 100.0 / requests.Count,
                string.Format(Localizer.T("Downloading {0} ({1} of {2})..."), request.Name, done, requests.Count)));
            var result = await _offlineDownload(request, folder, token);
            if (result.IsSuccess)
                downloaded += new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
            return result;
        }, AppContext.BaseDirectory);

        try
        {
            var report = await builder.BuildAsync(requests, zipPath, null, cancellationToken, packaging: () =>
            {
                if (outOfSpace || _freeSpace(directory) < downloaded)
                    throw new IOException(noSpace);
            });
            if (outOfSpace)
                return OperationResults.Fail<string>(OperationErrorCode.Unknown, noSpace);
            if (report.Skipped.Count > 0 || report.ZipPath is null)
                return OperationResults.Fail<string>(OperationErrorCode.PackageNotFound, string.Format(
                    Localizer.T("These packages could not be downloaded, so the media was not generated: {0}"),
                    string.Join(" ", report.Skipped.Select(item => $"{item.Name}: {item.Reason}"))));
            // Sem a dependência, o programa pode não instalar no Windows novo, sem internet. Versão diferente passa.
            var incomplete = report.Items.Where(item => item.MissingDependencies is not null).ToList();
            if (incomplete.Count > 0)
                return OperationResults.Fail<string>(OperationErrorCode.PackageNotFound, string.Format(
                    Localizer.T("These packages have a dependency that could not be prepared, so the media was not generated: {0}"),
                    string.Join(" ", incomplete.Select(item => $"{item.Name}: {string.Join(' ', item.MissingDependencies!)}"))));
            return OperationResults.Ok(report.ZipPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResults.Fail<string>(OperationErrorCode.Unknown, ex.Message);
        }
    }

    /// <summary>Online com um ZIP offline escolhido: a mídia leva só a lista dos pacotes dele, como coleção.</summary>
    private static async Task<OperationResult<string>> ListFromZipAsync(string zipPath, string directory,
        CancellationToken cancellationToken)
    {
        try
        {
            OfflineIndex? index = null;
            await using (var file = File.OpenRead(zipPath))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
            {
                if (archive.GetEntry(OfflinePackageBuilder.IndexFileName) is { } entry)
                {
                    await using var content = entry.Open();
                    index = await JsonSerializer.DeserializeAsync(content, OfflineIndexJsonContext.Default.OfflineIndex, cancellationToken);
                }
            }

            if (index?.Items is not { Count: > 0 } items)
                return Unreadable();

            // Os que ficaram fora do ZIP também são da coleção: online, podem ser baixados.
            var entries = items.Select(item => new BundleEntry(item.ProviderId, item.PackageId, item.Name))
                .Concat((index.Skipped ?? []).Select(item => new BundleEntry(item.ProviderId, item.PackageId, item.Name)));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, ProvisioningMediaLayout.OnlineCollectionFileName);
            await using (var output = File.Create(path))
                PackageBundleCodec.Write(output, new PackageBundle([.. entries]), BundleFormat.UniGetUI);
            return OperationResults.Ok(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return Unreadable();
        }

        static OperationResult<string> Unreadable() => OperationResults.Fail<string>(OperationErrorCode.InvalidArgument,
            Localizer.T("Could not read the package list of the offline ZIP. Choose Offline or an online collection."));
    }

    private static OperationResult<string?> Fail(OperationErrorCode code, string message) =>
        OperationResults.Fail<string?>(code, message);

    private void RaiseCards()
    {
        OnPropertyChanged(nameof(WinPeStatus));
        OnPropertyChanged(nameof(WinPeDetail));
        OnPropertyChanged(nameof(SettingsStatus));
        OnPropertyChanged(nameof(ProgramsStatus));
        OnPropertyChanged(nameof(ProgramsModeText));
        OnPropertyChanged(nameof(WindowsStatus));
        OnPropertyChanged(nameof(WinPeHasErrors));
        OnPropertyChanged(nameof(WindowsHasErrors));
        OnPropertyChanged(nameof(SettingsHasErrors));
        OnPropertyChanged(nameof(WindowsDetail));
        OnPropertyChanged(nameof(HasAppFolderWarning));
        OnPropertyChanged(nameof(HasProgramsProfileNotice));
        OnPropertyChanged(nameof(SkipsNetworkTest));
        OnPropertyChanged(nameof(OfflineStillDownloadsImage));
        OnPropertyChanged(nameof(OfflineStillNeedsNetworkBackup));
        OnPropertyChanged(nameof(OfflineStillDownloadsOffice));
    }

    [RelayCommand]
    private void Edit(string tab) => SelectedTab = int.Parse(tab, System.Globalization.CultureInfo.InvariantCulture);

    private static string Status(bool ready) => Localizer.T(ready ? "Ready" : "With errors");

    partial void OnSelectedTabChanged(int value) => CheckMedia();

    /// <summary>A página foi aberta pela navegação.</summary>
    public void OnEnter()
    {
        CheckMedia();
        _ = RefreshReleaseCatalogAsync();
    }

    public async Task RefreshReleaseCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (_releaseCatalogClient is null)
            return;

        var refreshed = await _releaseCatalogClient.RefreshAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        _dispatch(() =>
        {
            WinPe.Config.ApplyCatalog(refreshed);
            Target.ApplyCatalog(refreshed);
        });
    }

    // O ADK é verificado de forma assíncrona nas abas WinPE e Gerar Mídia, sem bloquear a tela.
    private void CheckMedia()
    {
        if (SelectedTab == SettingsTab)
            Settings.OnEnterSettingsTab();

        if (SelectedTab is not WinPeTab and not MediaTab)
            return;

        RaiseCards();
        _ = WinPe.OnEnterAsync();
    }
}
