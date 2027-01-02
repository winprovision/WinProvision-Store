using WinProvision.Extensions.WinPe.Disk;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.WinPe;

/// <summary>
/// Estado editável de todas as opções de <see cref="WinPeAutonomousConfig"/> e dos caminhos de entrada/saída
/// da página WinPE, sem dependência de Avalonia.
/// </summary>
public sealed partial class WinPeAutonomousConfigViewModel : ObservableObject
{
    private Guid _mediaId = Guid.NewGuid();
    private bool _suppressComponentPresetSwitch;
    private bool _suppressChangedEvent;

    public WinPeAutonomousConfigViewModel()
    {
        ExecutionModes =
        [
            new(WinPeExecutionMode.Autonomous, Localizer.T("Autonomous (unattended)")),
            new(WinPeExecutionMode.Interactive, Localizer.T("Interactive")),
        ];
        ImageSources =
        [
            new(WinPeImageSource.DownloadEsd, Localizer.T("Download in WinPE")),
            new(WinPeImageSource.IncludeOfficialEsd, Localizer.T("Download and include on media")),
            new(WinPeImageSource.LocalMedia, Localizer.T("Use local file")),
        ];
        WindowsReleases =
        [
            .. WindowsReleaseCatalog.LoadEmbedded().Releases
                .Select(r => new WinPeChoice<WindowsReleaseInfo>(r, r.DisplayName)),
        ];
        DownloadStrategies =
        [
            new(WinPeDownloadStrategy.StageOnTargetDisk, Localizer.T("Download to target disk before wiping (safer)")),
            new(WinPeDownloadStrategy.WipeThenDownload, Localizer.T("Wipe disk first, then download")),
        ];
        WipeScopes =
        [
            new(WinPeWipeScope.OsDiskOnly, Localizer.T("Windows disk only (default)")),
            new(WinPeWipeScope.AllSsd, Localizer.T("All internal SSDs")),
            new(WinPeWipeScope.AllHdd, Localizer.T("All internal HDDs")),
            new(WinPeWipeScope.AllInternal, Localizer.T("All internal disks")),
        ];
        OsDiskPolicies =
        [
            new(WinPeOsDiskPolicy.PreferNvmeThenSataSsdThenHdd, Localizer.T("Prefer NVMe, then SATA SSD, then HDD")),
            new(WinPeOsDiskPolicy.Nvme, Localizer.T("NVMe SSD only")),
            new(WinPeOsDiskPolicy.SataSsd, Localizer.T("SATA SSD only")),
            new(WinPeOsDiskPolicy.Hdd, Localizer.T("HDD only")),
        ];
        OsDiskTieBreakers =
        [
            new(WinPeOsDiskTieBreaker.AbortIfMultiple, Localizer.T("Abort if multiple disks match")),
            new(WinPeOsDiskTieBreaker.Largest, Localizer.T("Pick largest disk")),
            new(WinPeOsDiskTieBreaker.Smallest, Localizer.T("Pick smallest disk")),
        ];
        PartitionLayouts =
        [
            new(WinPePartitionLayout.Automatic, Localizer.T("Automatic")),
            new(WinPePartitionLayout.Gpt, "GPT (UEFI)"),
            new(WinPePartitionLayout.Mbr, "MBR (BIOS)"),
        ];
        RecoveryModes =
        [
            new(WinPeRecoveryMode.Partition, Localizer.T("Create recovery partition (WinRE)")),
            new(WinPeRecoveryMode.None, Localizer.T("No recovery partition")),
        ];
        FfuDestinationModes =
        [
            new(WinPeFfuDestinationMode.ExternalDrive, Localizer.T("External drive")),
            new(WinPeFfuDestinationMode.NetworkShare, Localizer.T("Network share (SMB)")),
        ];
        FfuCompressions =
        [
            new(WinPeFfuCompression.Default, Localizer.T("Default (compressed)")),
            new(WinPeFfuCompression.None, Localizer.T("None (required for splitting)")),
        ];
        AnswerFileModes =
        [
            new(WinPeAnswerFileMode.FromProvisioning, Localizer.T("Automatic")),
            new(WinPeAnswerFileMode.ImportedFile, Localizer.T("Import")),
            new(WinPeAnswerFileMode.None, Localizer.T("None")),
        ];
        PostInstallActions =
        [
            new(WinPePostInstallAction.Reboot, Localizer.T("Reboot")),
            new(WinPePostInstallAction.Shutdown, Localizer.T("Shut down")),
            new(WinPePostInstallAction.StayInWinPe, Localizer.T("Stay in WinPE")),
        ];
        FatalErrorShells =
        [
            new(WinPeFatalErrorShell.PowerShell, "PowerShell"),
            new(WinPeFatalErrorShell.Cmd, "CMD"),
            new(WinPeFatalErrorShell.None, Localizer.T("None")),
        ];
        ProfilePresets =
        [
            new(WinPeProfilePreset.Complete, Localizer.T("Complete (recommended)")),
            new(WinPeProfilePreset.Minimal, Localizer.T("Minimal")),
            new(WinPeProfilePreset.Custom, Localizer.T("Custom")),
        ];
        ScratchSpaceOptions =
        [
            new(32, "32 MB"),
            new(64, "64 MB"),
            new(128, "128 MB"),
            new(256, "256 MB"),
            new(512, "512 MB"),
        ];
        OutputTargets =
        [
            new(WinPeOutputTarget.UsbDualPartition, Localizer.T("USB drive")),
            new(WinPeOutputTarget.Iso, Localizer.T("ISO image (.iso)")),
            new(WinPeOutputTarget.Folder, Localizer.T("Local folder")),
        ];
        LanguageOptions =
        [
            new(FollowAnswerFileOption, Localizer.T("Follow Answer File")),
            .. UnattendCatalogs.Languages
                .Where(l => !string.IsNullOrWhiteSpace(l.Id))
                .Select(l => new WinPeChoice<string>(l.Id, Localizer.T(l.Name))),
        ];
        KeyboardOptions =
        [
            new(FollowAnswerFileOption, Localizer.T("Follow Answer File")),
            .. UnattendCatalogs.Keyboards
                .Where(k => !string.IsNullOrWhiteSpace(k.Id))
                .Select(k => new WinPeChoice<string>(k.Id, Localizer.T(k.Name))),
        ];

        _executionMode = ExecutionModes[0];
        _selectedLanguageOption = LanguageOptions[0];
        _selectedKeyboardOption = KeyboardOptions[0];
        _imageSource = ImageSources[0];
        _downloadRelease = WindowsReleases.FirstOrDefault(r => r.Value.IsDefault && r.Value.OsFamily == WindowsReleaseCatalogDocument.Windows11Family) ?? WindowsReleases[0];
        _downloadStrategy = DownloadStrategies[0];
        _wipeScope = WipeScopes[0];
        _osDiskPolicy = OsDiskPolicies[0];
        _osDiskTieBreaker = OsDiskTieBreakers[0];
        _partitionLayout = PartitionLayouts[0];
        _recoveryMode = RecoveryModes[0];
        _ffuDestinationMode = FfuDestinationModes[0];
        _ffuCompression = FfuCompressions[0];
        _answerFileMode = AnswerFileModes[0];
        _postInstallAction = PostInstallActions[0];
        _fatalErrorShell = FatalErrorShells[0];
        _profilePreset = ProfilePresets[0];
        _scratchSpace = ScratchSpaceOptions[^1];
        _outputTarget = OutputTargets[0];

        foreach (var component in WinPeOptionalComponentsCatalog.All)
        {
            OptionalComponents.Add(new WinPeOptionalComponentItem(
                component,
                component.EnabledByDefault,
                OnOptionalComponentToggled));
        }

        ApplyConfig(new WinPeAutonomousConfig());
        _suppressChangedEvent = true;
        try
        {
            SelectedLanguageOption = LanguageOptions[0];
            SelectedKeyboardOption = KeyboardOptions[0];
        }
        finally
        {
            _suppressChangedEvent = false;
        }
    }

    public event Action? ConfigChanged;

    // ---- Listas de opções ----
    public IReadOnlyList<WinPeChoice<WinPeExecutionMode>> ExecutionModes { get; }
    public IReadOnlyList<WinPeChoice<WinPeImageSource>> ImageSources { get; }
    public IReadOnlyList<WinPeChoice<WindowsReleaseInfo>> WindowsReleases { get; private set; }

    /// <summary>Atualiza a lista de versões suportadas preservando a escolha atual quando possível.</summary>
    public void ApplyCatalog(WindowsReleaseCatalogDocument catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!WindowsReleaseCatalog.Validate(catalog).IsSuccess)
            return;

        var currentId = DownloadRelease?.Value.Id;
        _suppressChangedEvent = true;
        try
        {
            WindowsReleases = [.. catalog.Releases.Select(r => new WinPeChoice<WindowsReleaseInfo>(r, r.DisplayName))];
            OnPropertyChanged(nameof(WindowsReleases));
            DownloadRelease = WindowsReleases.FirstOrDefault(r => string.Equals(r.Value.Id, currentId, StringComparison.OrdinalIgnoreCase))
                ?? WindowsReleases.FirstOrDefault(r => r.Value.IsDefault && r.Value.OsFamily == WindowsReleaseCatalogDocument.Windows11Family)
                ?? WindowsReleases[0];
        }
        finally
        {
            _suppressChangedEvent = false;
        }

        RaiseSummaries();
    }
    public IReadOnlyList<WinPeChoice<WinPeDownloadStrategy>> DownloadStrategies { get; }
    public IReadOnlyList<WinPeChoice<WinPeWipeScope>> WipeScopes { get; }
    public IReadOnlyList<WinPeChoice<WinPeOsDiskPolicy>> OsDiskPolicies { get; }
    public IReadOnlyList<WinPeChoice<WinPeOsDiskTieBreaker>> OsDiskTieBreakers { get; }
    public IReadOnlyList<WinPeChoice<WinPePartitionLayout>> PartitionLayouts { get; }
    public IReadOnlyList<WinPeChoice<WinPeRecoveryMode>> RecoveryModes { get; }
    public IReadOnlyList<WinPeChoice<WinPeFfuDestinationMode>> FfuDestinationModes { get; }
    public IReadOnlyList<WinPeChoice<WinPeFfuCompression>> FfuCompressions { get; }
    public IReadOnlyList<WinPeChoice<WinPeAnswerFileMode>> AnswerFileModes { get; }
    public IReadOnlyList<WinPeChoice<WinPePostInstallAction>> PostInstallActions { get; }
    public IReadOnlyList<WinPeChoice<WinPeFatalErrorShell>> FatalErrorShells { get; }
    public IReadOnlyList<WinPeChoice<WinPeProfilePreset>> ProfilePresets { get; }
    public IReadOnlyList<WinPeChoice<int>> ScratchSpaceOptions { get; }
    public const string FollowAnswerFileOption = "__follow__";

    public IReadOnlyList<WinPeChoice<WinPeOutputTarget>> OutputTargets { get; }
    public IReadOnlyList<WinPeChoice<string>> LanguageOptions { get; }
    public IReadOnlyList<WinPeChoice<string>> KeyboardOptions { get; }

    public ObservableCollection<WinPeOptionalComponentItem> OptionalComponents { get; } = [];

    // ---- Modo e localidade ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractiveMode))]
    [NotifyPropertyChangedFor(nameof(HasDestructiveDiskWarning))]
    [NotifyPropertyChangedFor(nameof(DownloadEditionIdLabel))]
    [NotifyPropertyChangedFor(nameof(BlockRepeatInstallLabel))]
    [NotifyPropertyChangedFor(nameof(DiskSectionSubtitle))]
    [NotifyPropertyChangedFor(nameof(SafetySectionSubtitle))]
    [NotifyPropertyChangedFor(nameof(ShowSecondaryDataLabel))]
    private WinPeChoice<WinPeExecutionMode> _executionMode;
    [ObservableProperty] private string _localeLanguage = "pt-BR";
    [ObservableProperty] private string _localeKeyboard = "0416:00010416";
    [ObservableProperty] private WinPeChoice<string> _selectedLanguageOption;
    [ObservableProperty] private WinPeChoice<string> _selectedKeyboardOption;

    public bool IsFollowingAnswerFileLanguage => SelectedLanguageOption.Value == FollowAnswerFileOption;
    public bool IsFollowingAnswerFileKeyboard => SelectedKeyboardOption.Value == FollowAnswerFileOption;

    partial void OnSelectedLanguageOptionChanged(WinPeChoice<string> value)
    {
        if (_suppressChangedEvent || value is null || value.Value == FollowAnswerFileOption)
            return;

        LocaleLanguage = value.Value;
        DownloadLanguageCode = value.Value.ToLowerInvariant();
    }

    partial void OnSelectedKeyboardOptionChanged(WinPeChoice<string> value)
    {
        if (_suppressChangedEvent || value is null || value.Value == FollowAnswerFileOption)
            return;

        LocaleKeyboard = value.Value;
    }

    /// <summary>Aplica idioma e teclado vindos da aba Arquivo de Resposta quando o WinPE está configurado para segui-los.</summary>
    public void SyncLocaleFromAnswerFile(string? language, string? keyboard)
    {
        if (IsFollowingAnswerFileLanguage && !string.IsNullOrWhiteSpace(language))
        {
            LocaleLanguage = language.Trim();
            DownloadLanguageCode = language.Trim().ToLowerInvariant();
        }

        if (IsFollowingAnswerFileKeyboard && !string.IsNullOrWhiteSpace(keyboard))
            LocaleKeyboard = keyboard.Trim();
    }

    partial void OnLocaleLanguageChanged(string value)
    {
        if (!_suppressChangedEvent && !string.IsNullOrWhiteSpace(value))
            DownloadLanguageCode = value.Trim().ToLowerInvariant();
    }

    public bool IsInteractiveMode => ExecutionMode.Value == WinPeExecutionMode.Interactive;
    public string DownloadEditionIdLabel => IsInteractiveMode
        ? Localizer.T("Default edition")
        : Localizer.T("Edition ID");
    public string BlockRepeatInstallLabel => IsInteractiveMode
        ? Localizer.T("Warn about repeat installation on same disk")
        : Localizer.T("Block repeat installation on same disk");
    public string DiskSectionSubtitle => IsInteractiveMode
        ? Localizer.T("Partitions, CompactOS and paging file.")
        : Localizer.T("Wipe scope, Windows disk selection, partitions, CompactOS and paging file.");
    public string SafetySectionSubtitle => IsInteractiveMode
        ? Localizer.T("Repeat-install warning, battery checks, reboot countdown and error shell.")
        : Localizer.T("Countdown before wiping, repeat-install protection, battery checks, post-install action and error shell.");

    // ---- 1. Imagem ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadImage))]
    [NotifyPropertyChangedFor(nameof(IsIncludeOfficialImage))]
    [NotifyPropertyChangedFor(nameof(IsLocalImage))]
    [NotifyPropertyChangedFor(nameof(HasDestructiveDiskWarning))]
    private WinPeChoice<WinPeImageSource> _imageSource;

    [ObservableProperty] private WinPeChoice<WindowsReleaseInfo> _downloadRelease;
    [ObservableProperty] private string _downloadLanguageCode = "pt-br";
    [ObservableProperty] private string _downloadArchitecture = "x64";
    [ObservableProperty] private string _downloadEditionId = "Professional";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDestructiveDiskWarning))]
    private WinPeChoice<WinPeDownloadStrategy> _downloadStrategy;
    [ObservableProperty] private bool _allowFallbackToWipe;
    [ObservableProperty] private bool _reuseExistingLocalEsd = true;
    [ObservableProperty] private bool _deleteCacheAfterApply = true;

    [ObservableProperty] private string _localImageSourcePath = string.Empty;
    [ObservableProperty] private string _localImageFileName = string.Empty;
    [ObservableProperty] private string _localSearchDirsText = "sources\nWinProvision\\Images";
    [ObservableProperty] private string _localEditionId = "Professional";
    [ObservableProperty] private string _localEditionIndexText = string.Empty;
    [ObservableProperty] private string _localExpectedSha256 = string.Empty;

    public bool IsDownloadImage => ImageSource.Value == WinPeImageSource.DownloadEsd;
    public bool IsIncludeOfficialImage => ImageSource.Value == WinPeImageSource.IncludeOfficialEsd;
    public bool IsLocalImage => ImageSource.Value == WinPeImageSource.LocalMedia;

    // ---- 2. Disco ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMultiDiskWipe))]
    [NotifyPropertyChangedFor(nameof(HasDestructiveDiskWarning))]
    [NotifyPropertyChangedFor(nameof(ShowSecondaryDataLabel))]
    private WinPeChoice<WinPeWipeScope> _wipeScope;

    [ObservableProperty] private WinPeChoice<WinPeOsDiskPolicy> _osDiskPolicy;
    [ObservableProperty] private WinPeChoice<WinPeOsDiskTieBreaker> _osDiskTieBreaker;
    [ObservableProperty] private string _secondaryDataLabelPrefix = "Data";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPartitionMap))]
    private WinPeChoice<WinPePartitionLayout> _partitionLayout;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EfiPartitionText))]
    private decimal? _systemPartitionMb = 300;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecoveryPartition))]
    private WinPeChoice<WinPeRecoveryMode> _recoveryMode;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecoveryPartitionText))]
    private decimal? _recoveryPartitionMb = 1000;
    [ObservableProperty] private decimal? _minimumOsDiskGb = 64;
    [ObservableProperty] private bool _requireEmptyDisk;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDestructiveDiskWarning))]
    private bool _allowUnknownMediaType;
    [ObservableProperty] private bool _compactOs;

    public bool IsMultiDiskWipe => WipeScope.Value != WinPeWipeScope.OsDiskOnly;
    // No interativo o escopo é escolhido no WinPE, então o rótulo pode ser necessário.
    public bool ShowSecondaryDataLabel => IsInteractiveMode || IsMultiDiskWipe;
    public bool HasRecoveryPartition => RecoveryMode.Value == WinPeRecoveryMode.Partition;

    /// <summary>O WinPE só particiona em GPT; com MBR escolhido não há mapa para mostrar.</summary>
    public bool ShowPartitionMap => PartitionLayout.Value != WinPePartitionLayout.Mbr;

    public string EfiPartitionText => $"EFI · {ToInt(SystemPartitionMb, 300)} MB";

    public string MsrPartitionText => $"MSR · {WinPeDiskpartScriptBuilder.MsrPartitionMb} MB";

    public string RecoveryPartitionText => $"WinRE · {ToInt(RecoveryPartitionMb, 1000)} MB";
    public bool HasDestructiveDiskWarning =>
        (!IsInteractiveMode && (WipeScope.Value != WinPeWipeScope.OsDiskOnly || AllowUnknownMediaType))
        || (IsDownloadImage && DownloadStrategy.Value == WinPeDownloadStrategy.WipeThenDownload);

    // ---- 3. Rede ----
    /// <summary>Programas "Offline" em Gerar mídia; a aba avisa aqui. Não vai no JSON salvo.</summary>
    [ObservableProperty] private bool _offlinePrograms;

    /// <summary>Download da imagem e backup FFU em rede não funcionam sem o teste.</summary>
    private bool RequiresNetworkTest => IsDownloadImage || (FfuEnabled && IsFfuNetworkShare);

    /// <summary>A pasta App escolhida à mão pode levar uma coleção online: com ela o teste não é dispensado.</summary>
    private bool SkipsOptionalNetworkTest => OfflinePrograms && string.IsNullOrWhiteSpace(BootstrapSourceDirectory)
        // Sem endereços, o teste fica ligado para o validador apontar o erro antes de a configuração ser salva.
        && SplitLines(NetworkTestEndpointsText).Count > 0;

    [ObservableProperty] private bool _testNetworkBeforeFormat;
    [ObservableProperty] private decimal? _networkWaitTimeoutSeconds = 120;
    [ObservableProperty] private string _networkTestEndpointsText = "https://download.microsoft.com\nhttps://go.microsoft.com";
    [ObservableProperty] private bool _proxyEnabled;
    [ObservableProperty] private string _proxyUrl = string.Empty;
    [ObservableProperty] private string _proxyUsername = string.Empty;
    [ObservableProperty] private string _proxyPassword = string.Empty;
    [ObservableProperty] private bool _ntpEnabled = true;
    [ObservableProperty] private string _ntpServersText = "time.windows.com\npool.ntp.org";
    [ObservableProperty] private decimal? _ntpMaxDriftMinutes = 5;
    [ObservableProperty] private bool _ntpFallbackHttpDate = true;

    // ---- 4. Arquivo de resposta, $OEM$, drivers, pacotes e WinProvision ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnswerFromProvisioning))]
    [NotifyPropertyChangedFor(nameof(IsAnswerImportedFile))]
    [NotifyPropertyChangedFor(nameof(HasAnswerFile))]
    private WinPeChoice<WinPeAnswerFileMode> _answerFileMode;
    [ObservableProperty] private string _answerFileSourcePath = string.Empty;
    [ObservableProperty] private string _answerFileRelativePath = ProvisioningMediaLayout.AnswerFileRelativePath;
    [ObservableProperty] private string _answerFileSha256 = string.Empty;

    [ObservableProperty] private bool _oemEnabled = true;
    [ObservableProperty] private string _oemSourceDirectory = string.Empty;
    [ObservableProperty] private string _oemRelativePath = "$OEM$";
    [ObservableProperty] private bool _oemFailOnError;

    [ObservableProperty] private string _driversSourceDirectory = string.Empty;
    [ObservableProperty] private string _driversRelativePath = "$WinPEDriver$";

    [ObservableProperty] private string _packagesSourceDirectory = string.Empty;
    [ObservableProperty] private string _packagesRelativePath = "$WinPEPackage$";

    [ObservableProperty] private string _bootstrapSourceDirectory = string.Empty;

    /// <summary>A pessoa escolheu importar: recebe a opção anterior, para voltar a ela se desistir. Carregar uma config não dispara.</summary>
    public event Action<WinPeChoice<WinPeAnswerFileMode>>? AnswerFileImportRequested;

    partial void OnAnswerFileModeChanged(WinPeChoice<WinPeAnswerFileMode> oldValue, WinPeChoice<WinPeAnswerFileMode> newValue)
    {
        if (!_suppressChangedEvent && newValue?.Value == WinPeAnswerFileMode.ImportedFile && oldValue is not null)
            AnswerFileImportRequested?.Invoke(oldValue);
    }

    public bool IsAnswerFromProvisioning => AnswerFileMode.Value == WinPeAnswerFileMode.FromProvisioning;
    public bool IsAnswerImportedFile => AnswerFileMode.Value == WinPeAnswerFileMode.ImportedFile;
    public bool HasAnswerFile => AnswerFileMode.Value != WinPeAnswerFileMode.None;

    // ---- 5. Backup FFU ----
    [ObservableProperty] private bool _ffuEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFfuExternalDrive))]
    [NotifyPropertyChangedFor(nameof(IsFfuNetworkShare))]
    private WinPeChoice<WinPeFfuDestinationMode> _ffuDestinationMode;
    [ObservableProperty] private string _ffuRelativePath = "Backups";
    [ObservableProperty] private string _ffuUncPath = string.Empty;
    [ObservableProperty] private string _ffuUsername = string.Empty;
    [ObservableProperty] private string _ffuPassword = string.Empty;
    [ObservableProperty] private WinPeChoice<WinPeFfuCompression> _ffuCompression;
    [ObservableProperty] private string _ffuSplitSizeMbText = string.Empty;
    [ObservableProperty] private bool _ffuAbortOnFailure = true;
    [ObservableProperty] private bool _ffuVerifySha256 = true;

    public bool IsFfuExternalDrive => FfuDestinationMode.Value == WinPeFfuDestinationMode.ExternalDrive;
    public bool IsFfuNetworkShare => FfuDestinationMode.Value == WinPeFfuDestinationMode.NetworkShare;

    // ---- 6. Proteções e comportamento ----
    [ObservableProperty] private decimal? _safetyCountdownSeconds = 30;
    [ObservableProperty] private bool _blockRepeatInstall = true;
    [ObservableProperty] private bool _warnOnBattery = true;
    [ObservableProperty] private bool _blockOnBattery;

    [ObservableProperty] private bool _highPerformancePowerPlan = true;
    [ObservableProperty] private bool _logToMedia = true;
    [ObservableProperty] private bool _pauseBeforeWipe;
    [ObservableProperty] private bool _pauseBeforeReboot;
    [ObservableProperty] private WinPeChoice<WinPePostInstallAction> _postInstallAction;
    [ObservableProperty] private decimal? _rebootCountdownSeconds = 10;
    [ObservableProperty] private WinPeChoice<WinPeFatalErrorShell> _fatalErrorShell;

    // ---- 7. WinPE ----
    [ObservableProperty] private WinPeChoice<WinPeProfilePreset> _profilePreset;
    [ObservableProperty] private bool _includePortugueseLangPack = true;
    [ObservableProperty] private WinPeChoice<int> _scratchSpace;
    [ObservableProperty] private bool _exportCompactBootWim = true;
    [ObservableProperty] private bool _injectDriversIntoBootWim = true;

    // ---- 8. Saída ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUsbOutput))]
    [NotifyPropertyChangedFor(nameof(IsIsoOutput))]
    [NotifyPropertyChangedFor(nameof(IsFolderOutput))]
    private WinPeChoice<WinPeOutputTarget> _outputTarget;

    [ObservableProperty] private string _isoOutputPath = string.Empty;
    [ObservableProperty] private bool _isoBootWithoutPrompt;
    [ObservableProperty] private string _folderOutputPath = string.Empty;

    public bool IsUsbOutput => OutputTarget.Value == WinPeOutputTarget.UsbDualPartition;
    public bool IsIsoOutput => OutputTarget.Value == WinPeOutputTarget.Iso;
    public bool IsFolderOutput => OutputTarget.Value == WinPeOutputTarget.Folder;

    partial void OnProfilePresetChanged(WinPeChoice<WinPeProfilePreset> value)
    {
        if (_suppressComponentPresetSwitch)
            return;

        if (value.Value == WinPeProfilePreset.Complete)
            SetSelectedOptionalComponents(WinPeOptionalComponentIds.DefaultEnabled);
        else if (value.Value == WinPeProfilePreset.Minimal)
            SetSelectedOptionalComponents([]);

        NotifyConfigChanged();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        RaiseSummaries();
        if (!_suppressChangedEvent)
            ConfigChanged?.Invoke();
    }

    /// <summary>Monta o objeto <see cref="WinPeAutonomousConfig"/> atual (incluindo senhas em memória para envio ao worker).</summary>
    public WinPeAutonomousConfig BuildConfig()
    {
        var isInteractive = IsInteractiveMode;
        var defaultDisk = new WinPeDiskConfig();
        var defaultSafety = new WinPeSafetyConfig();
        var defaultBehavior = new WinPeBehaviorConfig();

        var selectedIds = OptionalComponents
            .Where(c => c.IsSelected)
            .Select(c => c.Id)
            .ToList();

        var resolvedOrder = WinPeOptionalComponentsCatalog.ResolveInstallOrder(selectedIds);
        var normalizedComponents = resolvedOrder.IsSuccess && resolvedOrder.Value is not null
            ? resolvedOrder.Value.Select(c => c.Id).ToList()
            : selectedIds;

        return new WinPeAutonomousConfig
        {
            SchemaVersion = WinPeAutonomousConfig.CurrentSchemaVersion,
            Mode = ExecutionMode.Value,
            MediaId = _mediaId == Guid.Empty ? Guid.NewGuid() : _mediaId,
            Locale = new WinPeLocaleConfig
            {
                Language = LocaleLanguage.Trim(),
                Keyboard = LocaleKeyboard.Trim(),
            },
            Image = new WinPeImageConfig
            {
                Source = ImageSource.Value,
                Download = new WinPeDownloadImageConfig
                {
                    ReleaseId = DownloadRelease.Value.Id,
                    ReleaseLabel = DownloadRelease.Value.DisplayName,
                    CatalogUrl = DownloadRelease.Value.CatalogUrl,
                    CatalogFormat = DownloadRelease.Value.CatalogFormat,
                    LanguageCode = DownloadLanguageCode.Trim(),
                    Architecture = DownloadArchitecture.Trim(),
                    EditionId = DownloadEditionId.Trim(),
                    Strategy = DownloadStrategy.Value,
                    AllowFallbackToWipe = AllowFallbackToWipe,
                    ReuseExistingLocalEsd = ReuseExistingLocalEsd,
                    DeleteCacheAfterApply = DeleteCacheAfterApply,
                },
                Local = BuildLocalImageConfig(),
            },
            Disk = new WinPeDiskConfig
            {
                WipeScope = isInteractive ? defaultDisk.WipeScope : WipeScope.Value,
                OsDisk = isInteractive ? defaultDisk.OsDisk : OsDiskPolicy.Value,
                OsDiskTieBreaker = isInteractive ? defaultDisk.OsDiskTieBreaker : OsDiskTieBreaker.Value,
                SecondaryDataLabelPrefix = SecondaryDataLabelPrefix.Trim(),
                Layout = PartitionLayout.Value,
                SystemPartitionMb = ToInt(SystemPartitionMb, 300),
                Recovery = RecoveryMode.Value,
                RecoveryPartitionMb = ToInt(RecoveryPartitionMb, 1000),
                MinimumOsDiskGb = ToInt(MinimumOsDiskGb, 64),
                RequireEmptyDisk = isInteractive ? defaultDisk.RequireEmptyDisk : RequireEmptyDisk,
                AllowUnknownMediaType = isInteractive ? defaultDisk.AllowUnknownMediaType : AllowUnknownMediaType,
                CompactOs = CompactOs,
            },
            Network = new WinPeNetworkConfig
            {
                // Com imagem local o teste é opcional, e a mídia offline sai sem ele: o computador pode não ter rede.
                TestBeforeFormat = RequiresNetworkTest || (TestNetworkBeforeFormat && !SkipsOptionalNetworkTest),
                WaitTimeoutSeconds = ToInt(NetworkWaitTimeoutSeconds, 120),
                TestEndpoints = SplitLines(NetworkTestEndpointsText),
                Proxy = new WinPeProxyConfig
                {
                    Enabled = ProxyEnabled,
                    Url = NullIfWhiteSpace(ProxyUrl),
                    Username = NullIfWhiteSpace(ProxyUsername),
                    Password = string.IsNullOrEmpty(ProxyPassword) ? null : ProxyPassword,
                },
                Ntp = new WinPeNtpConfig
                {
                    Enabled = NtpEnabled,
                    Servers = SplitLines(NtpServersText),
                    MaxDriftMinutes = ToInt(NtpMaxDriftMinutes, 5),
                    FallbackHttpDate = NtpFallbackHttpDate,
                },
            },
            Ffu = new WinPeFfuConfig
            {
                Enabled = FfuEnabled,
                Destination = new WinPeFfuDestinationConfig
                {
                    Mode = FfuDestinationMode.Value,
                    RelativePath = NullIfWhiteSpace(FfuRelativePath),
                    UncPath = NullIfWhiteSpace(FfuUncPath),
                    Username = NullIfWhiteSpace(FfuUsername),
                    Password = string.IsNullOrEmpty(FfuPassword) ? null : FfuPassword,
                },
                Compress = FfuCompression.Value,
                SplitSizeMb = TryParseNullableInt(FfuSplitSizeMbText, out var parsedSplit) ? parsedSplit : -1,
                AbortOnFailure = FfuAbortOnFailure,
                VerifySha256 = FfuVerifySha256,
            },
            AnswerFile = new WinPeAnswerFileConfig
            {
                Mode = AnswerFileMode.Value,
                RelativePath = AnswerFileRelativePath.Trim(),
                Sha256 = NullIfWhiteSpace(AnswerFileSha256),
            },
            Drivers = new WinPeDriversConfig
            {
                RelativePath = DriversRelativePath.Trim(),
            },
            Packages = new WinPePackagesConfig
            {
                MsuRelativePath = NullIfWhiteSpace(PackagesRelativePath),
            },
            Oem = new WinPeOemConfig
            {
                Enabled = OemEnabled,
                RelativePath = OemRelativePath.Trim(),
                FailOnError = OemFailOnError,
            },
            Safety = new WinPeSafetyConfig
            {
                CountdownSeconds = isInteractive ? defaultSafety.CountdownSeconds : ToInt(SafetyCountdownSeconds, 30),
                BlockRepeatInstall = BlockRepeatInstall,
                WarnOnBattery = WarnOnBattery,
                BlockOnBattery = BlockOnBattery,
            },
            Behavior = new WinPeBehaviorConfig
            {
                HighPerformancePowerPlan = HighPerformancePowerPlan,
                LogToMedia = LogToMedia,
                PauseBeforeWipe = isInteractive ? defaultBehavior.PauseBeforeWipe : PauseBeforeWipe,
                PauseBeforeReboot = PauseBeforeReboot,
                PostInstallAction = isInteractive ? defaultBehavior.PostInstallAction : PostInstallAction.Value,
                RebootCountdownSeconds = ToInt(RebootCountdownSeconds, 10),
                OpenShellOnFatalError = FatalErrorShell.Value,
            },
            WinPe = new WinPeImageBuildConfig
            {
                ProfilePreset = ProfilePreset.Value,
                OptionalComponents = normalizedComponents,
                IncludePortugueseLangPack = IncludePortugueseLangPack,
                ScratchSpaceMb = ScratchSpace.Value,
                ExportCompactBootWim = ExportCompactBootWim,
                InjectDriversIntoBootWim = InjectDriversIntoBootWim,
                OutputTarget = OutputTarget.Value,
            },
        };
    }

    /// <summary>
    /// Monta a configuração pronta para salvar em arquivo JSON: NUNCA inclui senhas de proxy nem de compartilhamento SMB.
    /// </summary>
    public WinPeAutonomousConfig BuildSanitizedConfigForSave()
    {
        var config = BuildConfig();
        return config with
        {
            Network = config.Network with
            {
                // O arquivo guarda a escolha da pessoa, não o que a mídia offline dispensa.
                TestBeforeFormat = RequiresNetworkTest || TestNetworkBeforeFormat,
                Proxy = config.Network.Proxy with { Password = null },
            },
            Ffu = config.Ffu with
            {
                Destination = config.Ffu.Destination with { Password = null },
            },
        };
    }

    /// <summary>Aplica uma configuração carregada do JSON nos campos da interface.</summary>
    public void ApplyConfig(WinPeAutonomousConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        _suppressChangedEvent = true;
        _suppressComponentPresetSwitch = true;
        try
        {
            _mediaId = config.MediaId == Guid.Empty ? Guid.NewGuid() : config.MediaId;
            ExecutionMode = Find(ExecutionModes, config.Mode);
            LocaleLanguage = config.Locale.Language;
            LocaleKeyboard = config.Locale.Keyboard;
            SelectedLanguageOption = LanguageOptions.FirstOrDefault(o => string.Equals(o.Value, config.Locale.Language, StringComparison.OrdinalIgnoreCase)) ?? LanguageOptions[0];
            SelectedKeyboardOption = KeyboardOptions.FirstOrDefault(o => string.Equals(o.Value, config.Locale.Keyboard, StringComparison.OrdinalIgnoreCase)) ?? KeyboardOptions[0];

            ImageSource = Find(ImageSources, config.Image.Source);
            DownloadRelease = WindowsReleases.FirstOrDefault(r => string.Equals(r.Value.Id, config.Image.Download.ReleaseId, StringComparison.OrdinalIgnoreCase))
                ?? WindowsReleases.FirstOrDefault(r => r.Value.IsDefault && r.Value.OsFamily == WindowsReleaseCatalogDocument.Windows11Family)
                ?? WindowsReleases[0];
            DownloadLanguageCode = config.Image.Download.LanguageCode;
            DownloadArchitecture = config.Image.Download.Architecture;
            DownloadEditionId = config.Image.Download.EditionId;
            DownloadStrategy = Find(DownloadStrategies, config.Image.Download.Strategy);
            AllowFallbackToWipe = config.Image.Download.AllowFallbackToWipe;
            ReuseExistingLocalEsd = config.Image.Download.ReuseExistingLocalEsd;
            DeleteCacheAfterApply = config.Image.Download.DeleteCacheAfterApply;

            LocalImageFileName = config.Image.Local.FileName ?? string.Empty;
            LocalSearchDirsText = string.Join(Environment.NewLine, config.Image.Local.SearchDirs ?? []);
            LocalEditionId = config.Image.Local.EditionId ?? string.Empty;
            LocalEditionIndexText = config.Image.Local.EditionIndex?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            LocalExpectedSha256 = config.Image.Local.ExpectedSha256 ?? string.Empty;

            WipeScope = Find(WipeScopes, config.Disk.WipeScope);
            OsDiskPolicy = Find(OsDiskPolicies, config.Disk.OsDisk);
            OsDiskTieBreaker = Find(OsDiskTieBreakers, config.Disk.OsDiskTieBreaker);
            SecondaryDataLabelPrefix = config.Disk.SecondaryDataLabelPrefix;
            PartitionLayout = Find(PartitionLayouts, config.Disk.Layout);
            SystemPartitionMb = config.Disk.SystemPartitionMb;
            RecoveryMode = Find(RecoveryModes, config.Disk.Recovery);
            RecoveryPartitionMb = config.Disk.RecoveryPartitionMb;
            MinimumOsDiskGb = config.Disk.MinimumOsDiskGb;
            RequireEmptyDisk = config.Disk.RequireEmptyDisk;
            AllowUnknownMediaType = config.Disk.AllowUnknownMediaType;
            CompactOs = config.Disk.CompactOs;

            TestNetworkBeforeFormat = config.Network.TestBeforeFormat;
            NetworkWaitTimeoutSeconds = config.Network.WaitTimeoutSeconds;
            NetworkTestEndpointsText = string.Join(Environment.NewLine, config.Network.TestEndpoints ?? []);
            ProxyEnabled = config.Network.Proxy.Enabled;
            ProxyUrl = config.Network.Proxy.Url ?? string.Empty;
            ProxyUsername = config.Network.Proxy.Username ?? string.Empty;
            ProxyPassword = string.Empty;
            NtpEnabled = config.Network.Ntp.Enabled;
            NtpServersText = string.Join(Environment.NewLine, config.Network.Ntp.Servers ?? []);
            NtpMaxDriftMinutes = config.Network.Ntp.MaxDriftMinutes;
            NtpFallbackHttpDate = config.Network.Ntp.FallbackHttpDate;

            AnswerFileMode = Find(AnswerFileModes, config.AnswerFile.Mode);
            AnswerFileRelativePath = config.AnswerFile.RelativePath;
            AnswerFileSha256 = config.AnswerFile.Sha256 ?? string.Empty;
            DriversRelativePath = config.Drivers.RelativePath;
            PackagesRelativePath = config.Packages.MsuRelativePath ?? string.Empty;
            OemEnabled = config.Oem.Enabled;
            OemRelativePath = config.Oem.RelativePath;
            OemFailOnError = config.Oem.FailOnError;

            FfuEnabled = config.Ffu.Enabled;
            FfuDestinationMode = Find(FfuDestinationModes, config.Ffu.Destination.Mode);
            FfuRelativePath = config.Ffu.Destination.RelativePath ?? string.Empty;
            FfuUncPath = config.Ffu.Destination.UncPath ?? string.Empty;
            FfuUsername = config.Ffu.Destination.Username ?? string.Empty;
            FfuPassword = string.Empty;
            FfuCompression = Find(FfuCompressions, config.Ffu.Compress);
            FfuSplitSizeMbText = config.Ffu.SplitSizeMb?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            FfuAbortOnFailure = config.Ffu.AbortOnFailure;
            FfuVerifySha256 = config.Ffu.VerifySha256;

            SafetyCountdownSeconds = config.Safety.CountdownSeconds;
            BlockRepeatInstall = config.Safety.BlockRepeatInstall;
            WarnOnBattery = config.Safety.WarnOnBattery;
            BlockOnBattery = config.Safety.BlockOnBattery;

            HighPerformancePowerPlan = config.Behavior.HighPerformancePowerPlan;
            LogToMedia = config.Behavior.LogToMedia;
            PauseBeforeWipe = config.Behavior.PauseBeforeWipe;
            PauseBeforeReboot = config.Behavior.PauseBeforeReboot;
            PostInstallAction = Find(PostInstallActions, config.Behavior.PostInstallAction);
            RebootCountdownSeconds = config.Behavior.RebootCountdownSeconds;
            FatalErrorShell = Find(FatalErrorShells, config.Behavior.OpenShellOnFatalError);

            ProfilePreset = Find(ProfilePresets, config.WinPe.ProfilePreset);
            SetSelectedOptionalComponents(config.WinPe.OptionalComponents ?? []);
            IncludePortugueseLangPack = config.WinPe.IncludePortugueseLangPack;
            ScratchSpace = Find(ScratchSpaceOptions, config.WinPe.ScratchSpaceMb);
            ExportCompactBootWim = config.WinPe.ExportCompactBootWim;
            InjectDriversIntoBootWim = config.WinPe.InjectDriversIntoBootWim;
            OutputTarget = Find(OutputTargets, config.WinPe.OutputTarget);
        }
        finally
        {
            _suppressComponentPresetSwitch = false;
            _suppressChangedEvent = false;
        }

        NotifyConfigChanged();
    }

    /// <summary>Executa <see cref="WinPeConfigValidator"/> e valida os requisitos adicionais da UI (ADK, entradas e destino).</summary>
    public (IReadOnlyList<WinPeValidationMessage> Errors, IReadOnlyList<WinPeValidationMessage> Warnings) Validate(
        bool isEnvironmentReady,
        WinPeUsbCandidateItem? selectedUsb)
    {
        var config = BuildConfig();
        var result = WinPeConfigValidator.Validate(config);

        var errors = result.Errors
            .Select(e => new WinPeValidationMessage(e.Code, e.Message))
            .ToList();
        var warnings = result.Warnings
            .Select(w => new WinPeValidationMessage(w.Code, w.Message))
            .ToList();

        if (!isEnvironmentReady)
        {
            errors.Add(new("winpe.adk.notReady", Localizer.T("Windows ADK and WinPE add-on must be installed and ready before generating media.")));
        }

        if (config.Image.Source == WinPeImageSource.LocalMedia && string.IsNullOrWhiteSpace(LocalImageSourcePath))
        {
            errors.Add(new("ui.localImage.required", Localizer.T("Select a local Windows image file (.esd, .wim or .swm).")));
        }

        if (config.AnswerFile.Mode == WinPeAnswerFileMode.ImportedFile && string.IsNullOrWhiteSpace(AnswerFileSourcePath))
        {
            errors.Add(new("ui.answerFile.required", Localizer.T("Select an imported autounattend.xml file.")));
        }
        else if (config.AnswerFile.Mode == WinPeAnswerFileMode.ImportedFile)
        {
            var check = CheckImportedAnswerFile(AnswerFileSourcePath.Trim());
            errors.AddRange(check.Errors.Select(i => ImportedAnswerFileMessage("ui.answerFile.invalid", i)));
            warnings.AddRange(check.Warnings.Select(i => ImportedAnswerFileMessage("ui.answerFile.warning", i)));
        }

        if (IsLinkedFolder(BootstrapSourceDirectory))
        {
            errors.Add(new("ui.appFolder.link", Localizer.T("The WinProvision App folder is a link or junction. Choose the folder it points to.")));
        }
        else if (IsAppFolderWithoutInstaller(BootstrapSourceDirectory))
        {
            errors.Add(new("ui.appFolder.msi", Localizer.T("The WinProvision App folder has no MSI installer. Export it under Exports.")));
        }

        switch (config.WinPe.OutputTarget)
        {
            case WinPeOutputTarget.Iso:
                if (string.IsNullOrWhiteSpace(IsoOutputPath))
                    errors.Add(new("ui.iso.required", Localizer.T("Choose a destination .iso file path.")));
                else if (!IsoOutputPath.Trim().EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    errors.Add(new("ui.iso.extension", Localizer.T("The ISO output path must end with '.iso'.")));
                break;

            case WinPeOutputTarget.Folder:
                if (string.IsNullOrWhiteSpace(FolderOutputPath))
                    errors.Add(new("ui.folder.required", Localizer.T("Choose an output folder for the WinPE media.")));
                break;

            case WinPeOutputTarget.UsbDualPartition:
                if (selectedUsb is null || !selectedUsb.IsEligible)
                    errors.Add(new("ui.usb.required", Localizer.T("Select an eligible USB flash drive from the list.")));
                break;
        }

        return (errors, warnings);
    }

    private (string Path, DateTime Written, long Length, UnattendValidationResult Result)? _checkedAnswerFile;

    /// <summary>Estrutura do XML importado. Arquivo ausente não entra aqui: quem gera a mídia já o recusa.</summary>
    private UnattendValidationResult CheckImportedAnswerFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return UnattendValidationResult.Empty;

            // A validação roda a cada mudança na tela; o arquivo só é relido quando muda.
            if (_checkedAnswerFile is { } last && last.Path == path && last.Written == file.LastWriteTimeUtc && last.Length == file.Length)
                return last.Result;

            var result = UnattendValidator.ValidateXml(UnattendValidator.ReadFile(path));
            _checkedAnswerFile = (path, file.LastWriteTimeUtc, file.Length, result);
            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or UnattendException or ArgumentException or NotSupportedException)
        {
            return new([new("xml.read", exception.Message)], []);
        }
    }

    private static WinPeValidationMessage ImportedAnswerFileMessage(string code, UnattendIssue issue)
    {
        var text = issue.Arguments.Count == 0
            ? Localizer.T(issue.Template)
            : string.Format(CultureInfo.CurrentCulture, Localizer.T(issue.Template), [.. issue.Arguments]);
        return new(code, string.Format(CultureInfo.CurrentCulture, Localizer.T("Imported answer file: {0}"), text));
    }

    private void OnOptionalComponentToggled(WinPeOptionalComponentItem item, bool isSelected)
    {
        if (isSelected)
        {
            // Seleciona automaticamente todas as dependências transitivas exigidas pelo catálogo.
            var resolved = WinPeOptionalComponentsCatalog.ResolveInstallOrder([item.Id]);
            if (resolved.IsSuccess && resolved.Value is not null)
            {
                var required = new HashSet<string>(resolved.Value.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
                foreach (var candidate in OptionalComponents)
                {
                    if (required.Contains(candidate.Id))
                        candidate.SetSelectedSilently(true);
                }
            }
        }
        else
        {
            // Ao desmarcar uma dependência, desmarca também os componentes que dependem dela.
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { item.Id };
            bool changed;
            do
            {
                changed = false;
                foreach (var candidate in OptionalComponents)
                {
                    if (candidate.IsSelected && candidate.Dependencies.Any(d => removed.Contains(d)))
                    {
                        candidate.SetSelectedSilently(false);
                        removed.Add(candidate.Id);
                        changed = true;
                    }
                }
            }
            while (changed);
        }

        if (!_suppressComponentPresetSwitch && ProfilePreset.Value != WinPeProfilePreset.Custom)
        {
            _suppressComponentPresetSwitch = true;
            try
            {
                ProfilePreset = Find(ProfilePresets, WinPeProfilePreset.Custom);
            }
            finally
            {
                _suppressComponentPresetSwitch = false;
            }
        }

        NotifyConfigChanged();
    }

    private void SetSelectedOptionalComponents(IEnumerable<string> ids)
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = WinPeOptionalComponentsCatalog.ResolveInstallOrder(ids);
        if (resolved.IsSuccess && resolved.Value is not null)
        {
            foreach (var c in resolved.Value)
                selected.Add(c.Id);
        }
        else
        {
            foreach (var id in ids)
                selected.Add(id);
        }

        foreach (var item in OptionalComponents)
            item.SetSelectedSilently(selected.Contains(item.Id));
    }

    private void NotifyConfigChanged()
    {
        // Os componentes opcionais não passam por PropertyChanged.
        RaiseSummaries();
        if (!_suppressChangedEvent)
            ConfigChanged?.Invoke();
    }

    private static bool IsLinkedFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;

        var info = new DirectoryInfo(Path.TrimEndingDirectorySeparator(folder.Trim()));
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    /// <summary>Uma pasta que não existe fica para o gerador relatar; aqui só o que dá para corrigir antes do UAC.</summary>
    private static bool IsAppFolderWithoutInstaller(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;

        try
        {
            var path = folder.Trim();
            return Directory.Exists(path) && !Directory.EnumerateFiles(path).Any(ProvisioningMediaLayout.IsInstallerFileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static WinPeChoice<T> Find<T>(IReadOnlyList<WinPeChoice<T>> list, T value) where T : notnull =>
        list.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)) ?? list[0];

    private static int ToInt(decimal? value, int fallback) =>
        value.HasValue ? (int)Math.Round(value.Value, MidpointRounding.AwayFromZero) : fallback;

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<string> SplitLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        return text
            .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Campos da imagem local. No modo download eles ficam ocultos: o que o validador recusaria volta ao padrão,
    /// e o que é válido continua servindo de valor inicial no WinPE interativo.
    /// </summary>
    private WinPeLocalImageConfig BuildLocalImageConfig()
    {
        var local = new WinPeLocalImageConfig
        {
            FileName = NullIfWhiteSpace(LocalImageFileName),
            SearchDirs = SplitLines(LocalSearchDirsText),
            EditionId = NullIfWhiteSpace(LocalEditionId),
            // -1 faz o validador acusar o texto que não é número.
            EditionIndex = TryParseNullableInt(LocalEditionIndexText, out var parsedEditionIndex) ? parsedEditionIndex : -1,
            ExpectedSha256 = NullIfWhiteSpace(LocalExpectedSha256),
        };
        if (IsInteractiveMode)
            local = local with { EditionIndex = null };
        if (IsLocalImage)
            return local;

        var probe = new WinPeAutonomousConfig { Image = new WinPeImageConfig { Source = ImageSource.Value, Local = local } };
        var invalid = WinPeConfigValidator.Validate(probe).Errors.Select(e => e.Code).ToHashSet(StringComparer.Ordinal);
        var defaults = new WinPeLocalImageConfig();
        return new WinPeLocalImageConfig
        {
            FileName = invalid.Contains("image.local.fileName") ? defaults.FileName : local.FileName,
            SearchDirs = invalid.Contains("image.local.searchDirs.path") ? defaults.SearchDirs : local.SearchDirs,
            EditionId = invalid.Contains("image.local.editionId") ? defaults.EditionId : local.EditionId,
            EditionIndex = invalid.Contains("image.local.editionIndex") ? defaults.EditionIndex : local.EditionIndex,
            ExpectedSha256 = invalid.Contains("image.local.expectedSha256") ? defaults.ExpectedSha256 : local.ExpectedSha256,
        };
    }

    private static bool TryParseNullableInt(string? text, out int? value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = null;
            return true;
        }

        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }
}
