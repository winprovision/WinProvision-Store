using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>Linha de estado de um componente do ambiente WinPE (Deployment Tools, complemento WinPE ou oscdimg).</summary>
public sealed class WinPeComponentRow
{
    public WinPeComponentRow(
        WinPeComponentKind kind,
        string name,
        bool isInstalled,
        string stateText,
        StatusBadgeSeverity stateTone,
        string versionText,
        string pathText,
        string? detail = null)
    {
        Kind = kind;
        Name = name;
        IsInstalled = isInstalled;
        StateText = stateText;
        StateTone = stateTone;
        VersionText = versionText;
        PathText = pathText;
        Detail = detail ?? string.Empty;
    }

    public WinPeComponentKind Kind { get; }

    public string Name { get; }

    public bool IsInstalled { get; }

    public string StateText { get; }

    public StatusBadgeSeverity StateTone { get; }

    public string VersionText { get; }

    public string PathText { get; }

    public string Detail { get; }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>
/// Página WinPE: detecta e instala/repara pré-requisitos do Windows ADK, configura todas as opções do modo
/// autônomo (<see cref="WinPeAutonomousConfig"/>), lista pendrives somente leitura sem elevação e dispara
/// a geração da mídia (ISO, pendrive USB ou pasta) com progresso, cancelamento e confirmação destrutiva.
/// </summary>
public sealed partial class WinPeViewModel : ObservableObject
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IWinPeEnvironmentDetector _detector;
    private readonly IWinPePrerequisiteInstaller _installer;
    private readonly IWinPeAutonomousMediaClient? _mediaClient;
    private readonly IWinPeProvisioningAnswerFileService? _answerFileService;
    private readonly WindowsImageCacheService? _imageCacheService;
    private readonly string _imageCacheDirectory;
    private readonly Action<Action> _dispatch;
    private readonly string _temporaryDirectory;
    private CancellationTokenSource? _operationCts;
    private WinPeEnvironmentStatus? _lastStatus;

    public WinPeViewModel(
        IWinPeEnvironmentDetector detector,
        IWinPePrerequisiteInstaller installer,
        Action<Action>? dispatch = null,
        IWinPeAutonomousMediaClient? mediaClient = null,
        IWinPeProvisioningAnswerFileService? answerFileService = null,
        IWinPeUsbMediaCreator? usbMediaCreator = null,
        IWinPeVolumeInspector? volumeInspector = null,
        string? temporaryDirectory = null,
        WindowsImageCacheService? imageCacheService = null,
        string? imageCacheDirectory = null)
    {
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _dispatch = dispatch ?? (action => action());
        _mediaClient = mediaClient;
        _answerFileService = answerFileService;
        _imageCacheService = imageCacheService;
        _imageCacheDirectory = string.IsNullOrWhiteSpace(imageCacheDirectory)
            ? imageCacheService?.CacheDirectory ?? WindowsImageCacheService.GetDefaultCacheDirectory()
            : Path.GetFullPath(imageCacheDirectory);
        _temporaryDirectory = string.IsNullOrWhiteSpace(temporaryDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinProvision", "winpe-ipc")
            : temporaryDirectory;

        Config = new WinPeAutonomousConfigViewModel();
        Usb = new WinPeUsbSelectionViewModel(usbMediaCreator, volumeInspector, _dispatch);

        Config.ConfigChanged += Revalidate;
        Config.AnswerFileImportRequested += previous => _ = ImportAnswerFileAsync(previous);
        Usb.SelectionChanged += Revalidate;

        BackCommand = new RelayCommand(() => GoBack());
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy);
        InstallOrRepairCommand = new AsyncRelayCommand(InstallOrRepairAsync, () => CanShowInstallAction && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        GenerateMediaCommand = new AsyncRelayCommand(GenerateMediaAsync, () => CanGenerate);
        SaveConfigCommand = new AsyncRelayCommand(SaveConfigAsync, () => !IsBusy);
        LoadConfigCommand = new AsyncRelayCommand(LoadConfigAsync, () => !IsBusy);
        CheckProvisioningAnswerFileCommand = new AsyncRelayCommand(CheckProvisioningAnswerFileAsync, () => !IsBusy && _answerFileService is not null);

        BrowseLocalImageCommand = new AsyncRelayCommand(() => PickOpenIntoAsync(["*.esd", "*.wim", "*.swm"], path => Config.LocalImageSourcePath = path), () => !IsBusy);
        BrowseAnswerFileCommand = new AsyncRelayCommand(PickAnswerFileAsync, () => !IsBusy);
        BrowseOemFolderCommand = new AsyncRelayCommand(() => PickFolderIntoAsync(path => Config.OemSourceDirectory = path), () => !IsBusy);
        BrowseDriversFolderCommand = new AsyncRelayCommand(() => PickFolderIntoAsync(path => Config.DriversSourceDirectory = path), () => !IsBusy);
        BrowsePackagesFolderCommand = new AsyncRelayCommand(() => PickFolderIntoAsync(path => Config.PackagesSourceDirectory = path), () => !IsBusy);
        BrowseBootstrapFolderCommand = new AsyncRelayCommand(() => PickFolderIntoAsync(path => Config.BootstrapSourceDirectory = path), () => !IsBusy);
        BrowseIsoOutputCommand = new AsyncRelayCommand(() => PickSaveIntoAsync("WinProvision-WinPE.iso", path => Config.IsoOutputPath = path), () => !IsBusy);
        BrowseFolderOutputCommand = new AsyncRelayCommand(() => PickFolderIntoAsync(path => Config.FolderOutputPath = path), () => !IsBusy);
        OpenImageCacheFolderCommand = new RelayCommand(OpenImageCacheFolder);
        ClearImageCacheCommand = new RelayCommand(ClearImageCache, () => !IsBusy && HasCachedImages);

        RefreshImageCacheInfo();
        ResetComponents();
        Revalidate();
    }

    public WinPeAutonomousConfigViewModel Config { get; }

    public WinPeUsbSelectionViewModel Usb { get; }

    // Callbacks ligados pela View (mantém o ViewModel livre de Avalonia).
    public Action GoBack { get; set; } = () => { };
    public Func<string[], Task<string?>>? PickOpenFile { get; set; }
    public Func<string, Task<string?>>? PickSaveFile { get; set; }
    public Func<Task<string?>>? PickFolder { get; set; }
    public Action<string>? OpenFolder { get; set; }
    public Func<WinPeUsbCandidateItem, Task<bool>>? ConfirmUsbErase { get; set; }

    /// <summary>Disparado depois que um arquivo <c>winpe-config.json</c> é carregado com sucesso.</summary>
    public event Action<WinPeAutonomousConfig>? ConfigLoaded;

    /// <summary>
    /// Ligado pela página Provisionamento: monta na pasta indicada a <c>WinProvision\App\</c> com o que está nas abas e
    /// devolve o caminho dela, ou <c>null</c> se não há o que levar. Não é chamado com a pasta escolhida à mão.
    /// </summary>
    public Func<string, IProgress<OperationProgress>, CancellationToken, Task<OperationResult<string?>>>? PrepareAppFolder { get; set; }

    /// <summary>Retorna o JSON do catálogo de versões ativo para gravar como snapshot na mídia WinPE.</summary>
    public Func<string>? GetWindowsReleasesCatalogJson { get; set; }

    public IRelayCommand BackCommand { get; }
    public IAsyncRelayCommand CheckCommand { get; }
    public IAsyncRelayCommand InstallOrRepairCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public IAsyncRelayCommand GenerateMediaCommand { get; }
    public IAsyncRelayCommand SaveConfigCommand { get; }
    public IAsyncRelayCommand LoadConfigCommand { get; }
    public IAsyncRelayCommand CheckProvisioningAnswerFileCommand { get; }

    public IAsyncRelayCommand BrowseLocalImageCommand { get; }
    public IAsyncRelayCommand BrowseAnswerFileCommand { get; }
    public IAsyncRelayCommand BrowseOemFolderCommand { get; }
    public IAsyncRelayCommand BrowseDriversFolderCommand { get; }
    public IAsyncRelayCommand BrowsePackagesFolderCommand { get; }
    public IAsyncRelayCommand BrowseBootstrapFolderCommand { get; }
    public IAsyncRelayCommand BrowseIsoOutputCommand { get; }
    public IAsyncRelayCommand BrowseFolderOutputCommand { get; }
    public IRelayCommand OpenImageCacheFolderCommand { get; }
    public IRelayCommand ClearImageCacheCommand { get; }

    public string ImageCachePath => _imageCacheDirectory;

    [ObservableProperty] private string _imageCacheUsageText = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearImageCacheCommand))]
    private bool _hasCachedImages;
    [ObservableProperty] private string _officialImageStatusText = string.Empty;

    public ObservableCollection<WinPeComponentRow> Components { get; } = [];
    public ObservableCollection<WinPeValidationMessage> ValidationErrors { get; } = [];
    public ObservableCollection<WinPeValidationMessage> ValidationWarnings { get; } = [];
    public ObservableCollection<string> ResultWarnings { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgress))]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    [NotifyPropertyChangedFor(nameof(CanGenerate))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    private bool _hasStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowInstallAction))]
    [NotifyPropertyChangedFor(nameof(CanGenerate))]
    private bool _isReady;

    [ObservableProperty]
    private string _requiredVersion = WinPeRequiredVersions.AdkAndWinPeVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKitsRoot))]
    private string _kitsRoot = string.Empty;

    [ObservableProperty]
    private string _healthText = Localizer.T("WinPE health: not checked");

    [ObservableProperty]
    private StatusBadgeSeverity _healthTone = StatusBadgeSeverity.Info;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatusMessage))]
    private string _statusMessage = Localizer.T("WinPE environment not checked yet.");

    /// <summary>"Ambiente pronto" já aparece na linha das abas; aqui só o que for novidade.</summary>
    public bool ShowStatusMessage => StatusMessage.Length > 0 && StatusMessage != Localizer.T("WinPE environment is ready.");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private string _progressMessage = string.Empty;

    [ObservableProperty]
    private string _answerFileStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private WinPeAutonomousMediaGenerationResult? _lastResult;

    [ObservableProperty]
    private string _resultSummary = string.Empty;

    public bool ShowProgress => IsBusy;

    public bool HasKitsRoot => !string.IsNullOrWhiteSpace(KitsRoot);

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool CanShowInstallAction => HasStatus && !IsReady;

    public bool HasValidationErrors => ValidationErrors.Count > 0;

    /// <summary>Problemas do XML importado, mostrados junto do campo em que ele é escolhido.</summary>
    public string ImportedAnswerFileProblems => string.Join(Environment.NewLine, ValidationErrors.Concat(ValidationWarnings)
        .Where(m => m.Code is "ui.answerFile.invalid" or "ui.answerFile.warning")
        .Select(m => m.Message));

    public bool HasImportedAnswerFileProblems => ImportedAnswerFileProblems.Length > 0;

    public bool HasValidationWarnings => ValidationWarnings.Count > 0;

    public bool HasResult => LastResult is not null;

    public bool HasResultWarnings => ResultWarnings.Count > 0;

    public bool CanGenerate => !IsBusy && _mediaClient is not null && ValidationErrors.Count == 0;

    partial void OnIsBusyChanged(bool value)
    {
        CheckCommand.NotifyCanExecuteChanged();
        InstallOrRepairCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        GenerateMediaCommand.NotifyCanExecuteChanged();
        SaveConfigCommand.NotifyCanExecuteChanged();
        LoadConfigCommand.NotifyCanExecuteChanged();
        CheckProvisioningAnswerFileCommand.NotifyCanExecuteChanged();
        BrowseLocalImageCommand.NotifyCanExecuteChanged();
        BrowseAnswerFileCommand.NotifyCanExecuteChanged();
        BrowseOemFolderCommand.NotifyCanExecuteChanged();
        BrowseDriversFolderCommand.NotifyCanExecuteChanged();
        BrowsePackagesFolderCommand.NotifyCanExecuteChanged();
        BrowseBootstrapFolderCommand.NotifyCanExecuteChanged();
        BrowseIsoOutputCommand.NotifyCanExecuteChanged();
        BrowseFolderOutputCommand.NotifyCanExecuteChanged();
        ClearImageCacheCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasStatusChanged(bool value) => InstallOrRepairCommand.NotifyCanExecuteChanged();

    partial void OnIsReadyChanged(bool value)
    {
        InstallOrRepairCommand.NotifyCanExecuteChanged();
        Revalidate();
    }

    /// <summary>Chamado ao abrir a página: dispara a verificação sem bloquear a interface.</summary>
    public Task OnEnterAsync() => IsBusy ? Task.CompletedTask : CheckAsync();

    public void Revalidate()
    {
        var (errors, warnings) = Config.Validate(IsReady, Usb.SelectedCandidate);

        ValidationErrors.Clear();
        foreach (var err in errors)
            ValidationErrors.Add(err);

        ValidationWarnings.Clear();
        foreach (var warn in warnings)
            ValidationWarnings.Add(warn);

        OnPropertyChanged(nameof(HasValidationErrors));
        OnPropertyChanged(nameof(HasValidationWarnings));
        OnPropertyChanged(nameof(ImportedAnswerFileProblems));
        OnPropertyChanged(nameof(HasImportedAnswerFileProblems));
        OnPropertyChanged(nameof(CanGenerate));
        GenerateMediaCommand.NotifyCanExecuteChanged();
        RefreshImageCacheInfo();
        RefreshEstimate();
    }

    public void RefreshImageCacheInfo()
    {
        var stats = WindowsImageCacheService.GetStats(_imageCacheDirectory);
        HasCachedImages = stats.FileCount > 0;
        ImageCacheUsageText = stats.FileCount > 0
            ? string.Format(
                CultureInfo.CurrentCulture,
                Localizer.T("{0} in cache ({1} file(s))"),
                WinPeSizeFormatter.FormatBytes(stats.TotalBytes),
                stats.FileCount)
            : Localizer.T("Cache empty");

        var cachedPath = WindowsImageCacheService.FindCachedImage(
            _imageCacheDirectory,
            Config.DownloadRelease.Value.Id,
            Config.DownloadLanguageCode);
        OfficialImageStatusText = cachedPath is not null
            ? string.Format(
                CultureInfo.CurrentCulture,
                Localizer.T("Official image: {0} · {1} · {2} (ready in cache)"),
                Config.DownloadRelease.Label,
                Config.DownloadEditionId,
                Config.DownloadLanguageCode)
            : string.Format(
                CultureInfo.CurrentCulture,
                Localizer.T("Official image: {0} · {1} · {2} (downloaded before generating)"),
                Config.DownloadRelease.Label,
                Config.DownloadEditionId,
                Config.DownloadLanguageCode);
    }

    private void OpenImageCacheFolder()
    {
        Directory.CreateDirectory(_imageCacheDirectory);
        OpenFolder?.Invoke(_imageCacheDirectory);
    }

    private void ClearImageCache()
    {
        var result = WindowsImageCacheService.Clear(_imageCacheDirectory);
        if (!result.IsSuccess)
            ErrorMessage = result.Message ?? Localizer.T("Could not clear image cache.");
        else
            StatusMessage = Localizer.T("Image cache cleared.");
        RefreshImageCacheInfo();
        RefreshEstimate();
    }

    // ---- Tamanho estimado ----

    private string? _estimateKey;
    private CancellationTokenSource? _estimating;

    [ObservableProperty]
    private string _estimateText = string.Empty;


    private void RefreshEstimate()
    {
        long? officialImageBytes = null;
        if (Config.IsIncludeOfficialImage)
        {
            var cached = WindowsImageCacheService.FindCachedImage(
                _imageCacheDirectory,
                Config.DownloadRelease.Value.Id,
                Config.DownloadLanguageCode);
            officialImageBytes = cached is not null && File.Exists(cached)
                ? new FileInfo(cached).Length
                : Config.DownloadRelease.Value.OsFamily == WindowsReleaseCatalogDocument.Windows10Family
                    ? 4_500_000_000L
                    : 6_100_000_000L;
        }

        var inputs = new WinPeMediaSizeInputs(
            KitsRoot,
            [.. Config.OptionalComponents.Where(c => c.IsSelected).Select(c => c.Id)],
            Config.IncludePortugueseLangPack,
            Config.InjectDriversIntoBootWim,
            Config.IsLocalImage ? Config.LocalImageSourcePath : null,
            Config.DriversSourceDirectory,
            Config.PackagesSourceDirectory,
            Config.OemEnabled ? Config.OemSourceDirectory : null,
            Config.BootstrapSourceDirectory,
            officialImageBytes);

        // Só reconta quando muda o que entra na mídia: somar pastas grandes a cada tecla pesaria.
        var key = string.Join('|', inputs with { OptionalComponents = [] }, string.Join(',', inputs.OptionalComponents),
            Config.IsDownloadImage, Config.IsIncludeOfficialImage);
        if (key == _estimateKey)
            return;
        _estimateKey = key;

        _estimating?.Cancel();
        _estimating = new CancellationTokenSource();
        _ = EstimateAsync(inputs, Config.IsDownloadImage, _estimating.Token);
    }

    private async Task EstimateAsync(WinPeMediaSizeInputs inputs, bool downloads, CancellationToken cancellationToken)
    {
        try
        {
            var size = await Task.Run(() => WinPeMediaSizeEstimator.Estimate(inputs, cancellationToken), cancellationToken);
            _dispatch(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;
                EstimateText = size is not { } bytes
                    ? Localizer.T("Estimated size: available once the Windows ADK is installed.")
                    : string.Format(CultureInfo.CurrentCulture,
                        Localizer.T(downloads
                            ? "Estimated media size: about {0} (the Windows image is downloaded in WinPE and is not included)."
                            : "Estimated media size: about {0}."),
                        WinPeSizeFormatter.FormatBytes(bytes));
            });
        }
        catch (OperationCanceledException)
        {
            // Outra escolha chegou antes do fim da conta.
        }
    }

    public async Task CheckAsync()
    {
        if (IsBusy)
            return;

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = Localizer.T("Checking WinPE environment...");
        HealthText = Localizer.T("Checking...");
        HealthTone = StatusBadgeSeverity.Info;

        try
        {
            await DetectCoreAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("WinPE check cancelled.");
            if (_lastStatus is { } previous)
            {
                ApplyHealth(previous.Health);
            }
            else
            {
                HealthText = Localizer.T("WinPE health: not checked");
                HealthTone = StatusBadgeSeverity.Info;
            }
        }
        catch (Exception ex)
        {
            HealthText = Localizer.T("WinPE health: error");
            HealthTone = StatusBadgeSeverity.Error;
            ErrorMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Failed to check the WinPE environment: {0}"), ex.Message);
        }
        finally
        {
            _operationCts = null;
            ProgressMessage = string.Empty;
            IsBusy = false;
            // O ADK pode ter mudado no mesmo caminho: a estimativa é refeita.
            _estimateKey = null;
            Revalidate();
        }
    }

    public async Task InstallOrRepairAsync()
    {
        if (IsBusy)
            return;

        if (_lastStatus is not { } current)
        {
            ErrorMessage = Localizer.T("Check the WinPE environment before installing or repairing.");
            return;
        }

        if (current.IsReady)
            return;

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        IsBusy = true;
        ErrorMessage = string.Empty;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = Localizer.T("Installing WinPE prerequisites...");

        var progress = new DirectProgress(step => _dispatch(() => ApplyProgress(step)));

        try
        {
            var result = await Task.Run(() => _installer.InstallOrRepairAsync(current, progress, cts.Token), cts.Token);
            if (result.Status == OperationStatus.Cancelled || cts.IsCancellationRequested)
            {
                StatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("WinPE installation cancelled.")
                    : result.Message;
                return;
            }

            if (!result.IsSuccess)
            {
                ErrorMessage = result.Status == OperationStatus.RequiresElevation && string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("Elevation is required to install or repair the WinPE environment.")
                    : result.Message ?? Localizer.T("Failed to install or repair the WinPE environment.");
                return;
            }

            IsProgressIndeterminate = true;
            ProgressMessage = Localizer.T("Checking WinPE environment...");
            await DetectCoreAsync(cts.Token);

            if (result.Status is OperationStatus.NeedsReboot or OperationStatus.PartialSuccess && !string.IsNullOrWhiteSpace(result.Message))
                StatusMessage = result.Message;
            else if (IsReady)
                StatusMessage = result.Message ?? Localizer.T("WinPE installation completed.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("WinPE installation cancelled.");
        }
        catch (Exception ex)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                ? Localizer.T("Failed to install or repair the WinPE environment.")
                : ex.Message;
        }
        finally
        {
            _operationCts = null;
            ProgressMessage = string.Empty;
            IsBusy = false;
            _estimateKey = null;
            Revalidate();
        }
    }

    public async Task SaveConfigAsync()
    {
        if (IsBusy || PickSaveFile is null)
            return;

        var path = await PickSaveFile(WinPeAutonomousConfig.DefaultFileName);
        if (string.IsNullOrWhiteSpace(path))
            return;

        await SaveConfigToPathAsync(path);
    }

    /// <summary>Grava a configuração atual em JSON sem nunca persistir senhas de proxy ou SMB.</summary>
    public async Task<bool> SaveConfigToPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        ErrorMessage = string.Empty;
        try
        {
            var sanitized = Config.BuildSanitizedConfigForSave();
            var json = WinPeConfigSerializer.SerializeConfig(sanitized);
            await Task.Run(() => File.WriteAllText(path, json, Utf8NoBom), cancellationToken);
            StatusMessage = string.Format(
                CultureInfo.InvariantCulture,
                Localizer.T("Configuration saved to {0} (passwords are never saved)."),
                path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ErrorMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Could not save configuration: {0}"), ex.Message);
            return false;
        }
    }

    public async Task LoadConfigAsync()
    {
        if (IsBusy || PickOpenFile is null)
            return;

        var path = await PickOpenFile(["*.json"]);
        if (string.IsNullOrWhiteSpace(path))
            return;

        await LoadConfigFromPathAsync(path);
    }

    /// <summary>Carrega uma configuração JSON a partir de um arquivo local e atualiza a interface.</summary>
    public async Task<bool> LoadConfigFromPathAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        ErrorMessage = string.Empty;
        try
        {
            var json = await Task.Run(() => File.ReadAllText(path, Encoding.UTF8), cancellationToken);
            var parsed = WinPeConfigSerializer.DeserializeConfig(json);
            if (!parsed.IsSuccess || parsed.Value is null)
            {
                ErrorMessage = parsed.Message ?? Localizer.T("Failed to load WinPE configuration file.");
                return false;
            }

            Config.ApplyConfig(parsed.Value);
            ConfigLoaded?.Invoke(parsed.Value);
            Revalidate();
            StatusMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Configuration loaded from {0}."), path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ErrorMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Could not load configuration: {0}"), ex.Message);
            return false;
        }
    }

    public async Task CheckProvisioningAnswerFileAsync()
    {
        if (IsBusy || _answerFileService is null)
            return;

        ErrorMessage = string.Empty;
        AnswerFileStatusMessage = Localizer.T("Checking Provisioning saved plan...");

        try
        {
            var result = await Task.Run(() => _answerFileService.BuildFromSavedPlanAsync());
            if (result.IsSuccess && result.Value is { Length: > 0 })
            {
                AnswerFileStatusMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    Localizer.T("Provisioning plan is valid and ready ({0})."),
                    WinPeSizeFormatter.FormatBytes(result.Value.Length));
            }
            else
            {
                AnswerFileStatusMessage = result.Message ?? Localizer.T("Provisioning saved plan is not available or incompatible.");
            }
        }
        catch (Exception ex)
        {
            AnswerFileStatusMessage = string.Format(CultureInfo.InvariantCulture, Localizer.T("Failed to check Provisioning plan: {0}"), ex.Message);
        }
    }

    public async Task GenerateMediaAsync()
    {
        if (IsBusy)
            return;

        Revalidate();
        if (!CanGenerate || _mediaClient is null)
            return;

        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        IsBusy = true;
        ErrorMessage = string.Empty;
        ClearResult();
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        ProgressMessage = Localizer.T("Preparing WinPE media generation...");

        string? temporaryAnswerFilePath = null;
        string? temporaryAppFolder = null;
        FileStream? appFolderLock = null;

        try
        {
            var config = Config.BuildConfig();
            await Task.Run(DeleteLeftoverAppFolders, cts.Token);

            // O gerador nunca substitui uma ISO; avisar aqui evita o pedido de elevação à toa.
            if (config.WinPe.OutputTarget == WinPeOutputTarget.Iso)
            {
                var isoPath = Config.IsoOutputPath.Trim();
                if (await Task.Run(() => Path.Exists(isoPath), cts.Token))
                {
                    ErrorMessage = string.Format(CultureInfo.CurrentCulture, Localizer.T("The file '{0}' already exists. Choose another name or delete it before generating."), isoPath);
                    return;
                }
            }

            // 1. Arquivo de resposta: se vier do Provisionamento, gera XML compatível em arquivo temporário. Antes de baixar
            // qualquer coisa: um plano inválido falha logo, e editar a aba Windows depois não muda esta mídia.
            string? answerFileSourcePath = null;
            if (config.AnswerFile.Mode == WinPeAnswerFileMode.FromProvisioning)
            {
                if (_answerFileService is null)
                {
                    ErrorMessage = Localizer.T("Provisioning answer file service is not available.");
                    return;
                }

                ProgressMessage = Localizer.T("Building autounattend.xml from Provisioning saved plan...");
                var xmlResult = await Task.Run(() => _answerFileService.BuildFromSavedPlanAsync(cts.Token), cts.Token);
                if (!xmlResult.IsSuccess || xmlResult.Value is null || xmlResult.Value.Length == 0)
                {
                    ErrorMessage = xmlResult.Message ?? Localizer.T("Failed to build autounattend.xml from Provisioning saved plan.");
                    return;
                }

                temporaryAnswerFilePath = Path.Combine(_temporaryDirectory, $"winpe-answer-{Guid.NewGuid():N}.xml");
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(_temporaryDirectory);
                    File.WriteAllBytes(temporaryAnswerFilePath, xmlResult.Value);
                }, cts.Token);
                answerFileSourcePath = temporaryAnswerFilePath;
            }
            else if (config.AnswerFile.Mode == WinPeAnswerFileMode.ImportedFile)
            {
                answerFileSourcePath = NullIfWhiteSpace(Config.AnswerFileSourcePath);
            }

            // A pasta App é montada antes de pedir para apagar o pendrive: sem o instalador, nada é tocado.
            var appFolder = NullIfWhiteSpace(Config.BootstrapSourceDirectory);
            if (appFolder is null && PrepareAppFolder is not null)
            {
                temporaryAppFolder = Path.Combine(_temporaryDirectory, $"{AppFolderPrefix}{Guid.NewGuid():N}");
                Directory.CreateDirectory(_temporaryDirectory);
                // Enquanto a trava estiver aberta, outra geração não apaga esta pasta como sobra.
                appFolderLock = LockAppFolder(temporaryAppFolder);
                ProgressMessage = Localizer.T("Preparing the App folder for the media...");
                var prepared = await PrepareAppFolder(temporaryAppFolder,
                    new DirectProgress(step => _dispatch(() => ApplyProgress(step))), cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (!prepared.IsSuccess)
                {
                    ErrorMessage = prepared.Message ?? Localizer.T("Failed to generate WinPE media.");
                    return;
                }

                appFolder = prepared.Value;
                IsProgressIndeterminate = true;
            }

            // 2. Para pendrive USB: atualiza a lista, confere se o disco não mudou e exige confirmação APAGAR.
            WinPeUsbTarget? usbTarget = null;
            if (config.WinPe.OutputTarget == WinPeOutputTarget.UsbDualPartition)
            {
                if (ConfirmUsbErase is null)
                {
                    ErrorMessage = Localizer.T("USB confirmation dialog is required before erasing a drive.");
                    return;
                }

                ProgressMessage = Localizer.T("Refreshing USB drives before confirmation...");
                var usbConfirm = await Usb.RevalidateAndConfirmAsync(ConfirmUsbErase, cts.Token);
                if (usbConfirm.Status == OperationStatus.Cancelled)
                {
                    StatusMessage = usbConfirm.Message ?? Localizer.T("WinPE media generation cancelled.");
                    return;
                }

                if (!usbConfirm.IsSuccess || usbConfirm.Value is null)
                {
                    ErrorMessage = usbConfirm.Message ?? Localizer.T("USB drive validation failed.");
                    return;
                }

                usbTarget = usbConfirm.Value;
            }

            // 2b. Se "Baixar e incluir na mídia", baixa/confere no cache ANTES de pedir UAC.
            string? effectiveLocalImagePath = Config.IsLocalImage ? NullIfWhiteSpace(Config.LocalImageSourcePath) : null;
            string? officialExpectedHash = null;
            if (config.Image.Source == WinPeImageSource.IncludeOfficialEsd)
            {
                if (_imageCacheService is null)
                {
                    ErrorMessage = Localizer.T("Official image download service is not available.");
                    return;
                }

                ProgressMessage = Localizer.T("Checking and downloading official Windows image...");
                var dlProgress = new DirectProgress(step => _dispatch(() => ApplyProgress(step)));
                var dlResult = await _imageCacheService.EnsureDownloadedAsync(
                    config.Image.Download,
                    _imageCacheDirectory,
                    dlProgress,
                    cts.Token);
                if (dlResult.Status == OperationStatus.Cancelled)
                {
                    StatusMessage = dlResult.Message ?? Localizer.T("WinPE media generation cancelled.");
                    return;
                }

                if (!dlResult.IsSuccess)
                {
                    ErrorMessage = dlResult.Message ?? Localizer.T("Failed to download official Windows image.");
                    return;
                }

                effectiveLocalImagePath = dlResult.Value.FilePath;
                officialExpectedHash = dlResult.Value.Image.Hash;
                RefreshImageCacheInfo();
                IsProgressIndeterminate = true;
            }

            // 3. Montar o pedido completo para o destino escolhido (ISO, USB ou Pasta).
            var request = new WinPeAutonomousMediaGenerationRequest
            {
                Config = config,
                AnswerFileSourcePath = answerFileSourcePath,
                OemSourceDirectory = config.Oem.Enabled ? NullIfWhiteSpace(Config.OemSourceDirectory) : null,
                DriversSourceDirectory = NullIfWhiteSpace(Config.DriversSourceDirectory),
                PackagesSourceDirectory = NullIfWhiteSpace(Config.PackagesSourceDirectory),
                BootstrapSourceDirectory = appFolder,
                // O campo some da tela ao escolher download: um caminho antigo levaria GBs à mídia sem aviso.
                LocalImageSourcePath = effectiveLocalImagePath,
                OfficialImageExpectedHash = officialExpectedHash,
                ImageCacheDirectory = config.Image.Source == WinPeImageSource.IncludeOfficialEsd ? _imageCacheDirectory : null,
                WindowsReleasesCatalogJson = GetWindowsReleasesCatalogJson?.Invoke(),
                Iso = config.WinPe.OutputTarget == WinPeOutputTarget.Iso
                    ? new WinPeIsoTarget
                    {
                        OutputIsoPath = Config.IsoOutputPath.Trim(),
                        BootWithoutPrompt = Config.IsoBootWithoutPrompt,
                    }
                    : null,
                Usb = config.WinPe.OutputTarget == WinPeOutputTarget.UsbDualPartition ? usbTarget : null,
                Folder = config.WinPe.OutputTarget == WinPeOutputTarget.Folder
                    ? new WinPeFolderTarget
                    {
                        OutputDirectory = Config.FolderOutputPath.Trim(),
                    }
                    : null,
            };

            ProgressMessage = Localizer.T("Waiting for administrator permission and starting WinPE media generation...");
            var progress = new DirectProgress(step => _dispatch(() => ApplyProgress(step)));

            var result = await Task.Run(() => _mediaClient.GenerateAsync(request, progress, cts.Token), cts.Token);
            // Só o status conta: o cancelamento pode chegar depois de a mídia ficar pronta ou de uma falha real.
            if (result.Status == OperationStatus.Cancelled)
            {
                StatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("WinPE media generation cancelled.")
                    : result.Message;
                return;
            }

            if (!result.IsSuccess || result.Value is null)
            {
                ErrorMessage = result.Status == OperationStatus.RequiresElevation && string.IsNullOrWhiteSpace(result.Message)
                    ? Localizer.T("Administrator permission is required to generate WinPE media.")
                    : result.Message ?? Localizer.T("Failed to generate WinPE media.");
                return;
            }

            ApplyResult(result.Value, result.Message);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusMessage = Localizer.T("WinPE media generation cancelled.");
        }
        catch (Exception ex)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                ? Localizer.T("Failed to generate WinPE media.")
                : ex.Message;
        }
        finally
        {
            TryDeleteFile(temporaryAnswerFilePath);
            TryDeleteDirectory(temporaryAppFolder);
            appFolderLock?.Dispose();
            _operationCts = null;
            ProgressMessage = string.Empty;
            IsBusy = false;
            Revalidate();
        }
    }

    private void Cancel() => _operationCts?.Cancel();

    private async Task DetectCoreAsync(CancellationToken cancellationToken)
    {
        var status = await Task.Run(() => _detector.DetectAsync(cancellationToken), cancellationToken);
        ApplyStatus(status);
    }

    private void ApplyProgress(OperationProgress step)
    {
        if (!string.IsNullOrWhiteSpace(step.Message))
            ProgressMessage = step.Message;

        if (step.Percentage is { } pct)
        {
            IsProgressIndeterminate = false;
            ProgressValue = Math.Clamp(pct, 0, 100);
        }
        else
        {
            IsProgressIndeterminate = true;
        }
    }

    private void ApplyStatus(WinPeEnvironmentStatus status)
    {
        _lastStatus = status;
        HasStatus = true;
        IsReady = status.IsReady;
        RequiredVersion = string.IsNullOrWhiteSpace(status.RequiredVersion)
            ? WinPeRequiredVersions.AdkAndWinPeVersion
            : status.RequiredVersion;
        KitsRoot = status.KitsRoot ?? string.Empty;
        ApplyHealth(status.Health);
        StatusMessage = !string.IsNullOrWhiteSpace(status.Message)
            ? status.Message
            : status.IsReady
                ? Localizer.T("WinPE environment is ready.")
                : string.Empty;

        Components.Clear();
        Components.Add(ToRow(status.DeploymentTools));
        Components.Add(ToRow(status.WinPeAddon));
        Components.Add(ToRow(status.Oscdimg));
    }

    private void ApplyResult(WinPeAutonomousMediaGenerationResult result, string? message)
    {
        LastResult = result;
        ResultWarnings.Clear();
        foreach (var warning in result.Warnings)
            ResultWarnings.Add(warning);
        OnPropertyChanged(nameof(HasResultWarnings));

        ResultSummary = result.Target switch
        {
            WinPeOutputTarget.Iso => string.Format(
                CultureInfo.InvariantCulture,
                Localizer.T("ISO created: {0} ({1})"),
                result.OutputIsoPath ?? string.Empty,
                WinPeSizeFormatter.FormatBytes(result.OutputIsoSizeBytes ?? 0)),
            WinPeOutputTarget.UsbDualPartition => string.Format(
                CultureInfo.InvariantCulture,
                Localizer.T("USB Disk {0} ready — Boot: {1}, Data: {2} ({3} boot + {4} data files, {5})"),
                result.UsbDiskNumber ?? 0,
                result.UsbFat32VolumeRoot ?? string.Empty,
                result.UsbNtfsVolumeRoot ?? string.Empty,
                result.UsbBootFilesCopied ?? 0,
                result.UsbDataFilesCopied ?? 0,
                WinPeSizeFormatter.FormatBytes(result.UsbTotalBytesCopied ?? 0)),
            WinPeOutputTarget.Folder => string.Format(
                CultureInfo.InvariantCulture,
                Localizer.T("Media folder created: {0}"),
                result.OutputFolderPath ?? result.StagingDirectory),
            _ => message ?? Localizer.T("WinPE media generated successfully."),
        };

        StatusMessage = string.IsNullOrWhiteSpace(message)
            ? Localizer.T("WinPE media generated successfully.")
            : message;
    }

    private void ClearResult()
    {
        LastResult = null;
        ResultSummary = string.Empty;
        ResultWarnings.Clear();
        OnPropertyChanged(nameof(HasResultWarnings));
    }

    private void ApplyHealth(WinPeEnvironmentHealth health)
    {
        (HealthText, HealthTone) = health switch
        {
            WinPeEnvironmentHealth.Ready => (Localizer.T("Ready"), StatusBadgeSeverity.Success),
            WinPeEnvironmentHealth.Missing => (Localizer.T("WinPE health: missing"), StatusBadgeSeverity.Error),
            WinPeEnvironmentHealth.Partial => (Localizer.T("WinPE health: partial"), StatusBadgeSeverity.Warning),
            WinPeEnvironmentHealth.VersionMismatch => (Localizer.T("WinPE health: version mismatch"), StatusBadgeSeverity.Error),
            WinPeEnvironmentHealth.Outdated => (Localizer.T("WinPE health: outdated"), StatusBadgeSeverity.Warning),
            WinPeEnvironmentHealth.UnsupportedLine => (Localizer.T("WinPE health: unsupported line"), StatusBadgeSeverity.Error),
            _ => (Localizer.T("WinPE health: not checked"), StatusBadgeSeverity.Info),
        };
    }

    private void ResetComponents()
    {
        var notChecked = Localizer.T("WinPE health: not checked");
        var notAvailable = Localizer.T("Not available");
        Components.Clear();
        Components.Add(new WinPeComponentRow(WinPeComponentKind.DeploymentTools, ComponentName(WinPeComponentKind.DeploymentTools), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
        Components.Add(new WinPeComponentRow(WinPeComponentKind.WinPeAddon, ComponentName(WinPeComponentKind.WinPeAddon), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
        Components.Add(new WinPeComponentRow(WinPeComponentKind.Oscdimg, ComponentName(WinPeComponentKind.Oscdimg), false, notChecked, StatusBadgeSeverity.Info, notAvailable, notAvailable));
    }

    private async Task PickOpenIntoAsync(string[] patterns, Action<string> assign)
    {
        if (PickOpenFile is null)
            return;

        var selected = await PickOpenFile(patterns);
        if (!string.IsNullOrWhiteSpace(selected))
            assign(selected);
    }

    private Task PickAnswerFileAsync() => PickOpenIntoAsync(["*.xml"], path =>
    {
        Config.AnswerFileSourcePath = path;
        // Escolher o mesmo arquivo de novo, já corrigido, não muda o caminho.
        Revalidate();
    });

    /// <summary>Escolher <b>Importar</b> já abre o Explorer; desistir sem nenhum arquivo volta à opção anterior.</summary>
    private async Task ImportAnswerFileAsync(WinPeChoice<WinPeAnswerFileMode> previous)
    {
        if (PickOpenFile is null)
            return;

        await PickAnswerFileAsync();
        if (Config.IsAnswerImportedFile && string.IsNullOrWhiteSpace(Config.AnswerFileSourcePath))
            Config.AnswerFileMode = previous;
    }

    private async Task PickSaveIntoAsync(string suggestedName, Action<string> assign)
    {
        if (PickSaveFile is null)
            return;

        var selected = await PickSaveFile(suggestedName);
        if (!string.IsNullOrWhiteSpace(selected))
            assign(selected);
    }

    private async Task PickFolderIntoAsync(Action<string> assign)
    {
        if (PickFolder is null)
            return;

        var selected = await PickFolder();
        if (!string.IsNullOrWhiteSpace(selected))
            assign(selected);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private const string AppFolderPrefix = "winpe-app-";

    private static FileStream LockAppFolder(string folder) => new(folder + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
        FileShare.None, 1, FileOptions.DeleteOnClose);

    // Sobras de uma geração interrompida (queda, desligamento): podem ter gigabytes.
    private void DeleteLeftoverAppFolders()
    {
        if (!Directory.Exists(_temporaryDirectory))
            return;

        foreach (var folder in Directory.GetDirectories(_temporaryDirectory, AppFolderPrefix + "*"))
        {
            try
            {
                using var owned = LockAppFolder(folder);
                TryDeleteDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Em uso por outra geração.
            }
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        try
        {
            if (path is not null && Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço na limpeza da pasta App temporária.
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço na limpeza do XML temporário.
        }
    }

    private static WinPeComponentRow ToRow(WinPeComponentStatus component)
    {
        var notAvailable = Localizer.T("Not available");
        return new WinPeComponentRow(
            component.Kind,
            ComponentName(component.Kind),
            component.IsInstalled,
            component.IsInstalled ? Localizer.T("Installed") : Localizer.T("Not installed"),
            component.IsInstalled ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Error,
            string.IsNullOrWhiteSpace(component.Version) ? notAvailable : component.Version,
            string.IsNullOrWhiteSpace(component.Path) ? notAvailable : component.Path,
            component.Detail);
    }

    private static string ComponentName(WinPeComponentKind kind) => kind switch
    {
        WinPeComponentKind.DeploymentTools => Localizer.T("Deployment Tools (ADK)"),
        WinPeComponentKind.WinPeAddon => Localizer.T("WinPE add-on"),
        WinPeComponentKind.Oscdimg => Localizer.T("oscdimg (ISO creation)"),
        _ => kind.ToString(),
    };

    private sealed class DirectProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }
}
