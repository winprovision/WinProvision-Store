using WinProvision.Platform.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Settings;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Gui.Shared.Models;
using Avalonia.Media.Imaging;
using WinProvision.Providers.Provisioning.Office;

namespace WinProvision.Gui.Features.Office;

/// <summary>Item de lista suspensa: o valor enviado ao ODT e o texto mostrado.</summary>
public sealed record OfficeChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Aplicativo mostrado como linha. <see cref="ProductId"/> preenchido = produto à parte (Visio, Project).</summary>
public sealed record OfficeApp(string Id, string Name, string? ProductId = null);

/// <summary>As ações do motor que alteram o disco ou o sistema e a leitura do que já está instalado.</summary>
public sealed record OfficeActions(
    Func<OfficeDeploymentToolSource?, OfficeDeploymentPlan, IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> Install,
    Func<OfficeInstallation?>? Detect = null,
    Func<OfficeDeploymentToolSource?, OfficeDeploymentPlan, string, IProgress<OperationProgress>, CancellationToken, Task<OperationResult>>? Download = null,
    Func<OdtInstallation?>? LocateOdt = null,
    Func<IProgress<OperationProgress>, CancellationToken, Task<OperationResult<OdtInstallation>>>? ProvisionOdt = null,
    Func<bool, IProgress<OperationProgress>, CancellationToken, Task<OperationResult>>? Uninstall = null);

/// <summary>O que o modal "Opções avançadas" edita; os valores iniciais são os padrões.</summary>
public sealed record OfficeAdvancedOptions
{
    public IReadOnlyList<string> AdditionalLanguages { get; init; } = [];
    public string Version { get; init; } = "";
    public bool MigrateArch { get; init; }
    public string UpdatePath { get; init; } = "";
    public bool RemoveMsi { get; init; }
    public bool ForceShutdown { get; init; }
    public bool PinTaskbarIcons { get; init; }
    public string PidKey { get; init; } = "";
    public bool AutoActivate { get; init; }
    public bool SharedLicensing { get; init; }
}

/// <summary>Idioma adicional ao principal.</summary>
public sealed partial class OfficeLanguageOption(string value, string label) : ObservableObject
{
    public string Value { get; } = value;

    public string Label { get; } = label;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Falso quando é o idioma principal.</summary>
    [ObservableProperty]
    private bool _isOffered = true;
}

/// <summary>Linha de aplicativo, com o ícone vindo do CDN.</summary>
public sealed partial class OfficeRow : ExtensionItemViewModel
{
    [ObservableProperty]
    private Bitmap? _image;

    /// <summary>Produto à parte (Visio, Project): vai na seção de produtos adicionais.</summary>
    public bool IsExtra { get; init; }

    /// <summary>Nome curto do painel "Neste computador".</summary>
    public string ShortTitle { get; init; } = "";

    [ObservableProperty]
    private bool _isInstalled;
}

/// <summary>
/// Motor da página Office: guarda as configurações gerais (as de "Opções de instalação") e monta um
/// <see cref="OfficeDeploymentPlan"/> por produto para instalar ou exportar o <c>configuration.xml</c>.
/// </summary>
public sealed partial class OfficeViewModel : ExtensionPageViewModelBase
{
    private readonly OfficeActions _actions;
    private readonly Func<string, Task<bool>> _confirmInstall;
    private readonly string _defaultToolUrl;
    private readonly string _defaultToolSha256;
    private CancellationTokenSource? _running;

    public OfficeViewModel(
        OfficeActions actions,
        Func<string, Task<bool>> confirmInstall,
        string? toolUrl = null,
        string? toolSha256 = null)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _confirmInstall = confirmInstall ?? throw new ArgumentNullException(nameof(confirmInstall));
        _defaultToolUrl = toolUrl ?? string.Empty;
        _defaultToolSha256 = toolSha256 ?? string.Empty;
        Products = [.. OfficeCatalog.Products.Where(p => IsSuite(p.ProductId)).Select(p => new OfficeChoice(p.ProductId, p.DisplayName))];
        _selectedProduct = Pick(Products, new OfficeSettings().Product);
        _selectedArchitecture = Architectures[0];
        _selectedChannel = Channels[0];
        _selectedLanguage = Languages[0];
        _displayLevel = DisplayLevels[0];
        _toolUrl = _defaultToolUrl;
        _toolSha256 = _defaultToolSha256;
        CancelCommand = new RelayCommand(() => _running?.Cancel(), () => IsBusy);

        Title = "Office";
        SearchPlaceholder = Localizer.T("Search Office apps");
        _cancel = new(Localizer.T("Cancel"), CancelCommand) { IsVisible = false };
        _install = new(string.Format(Localizer.T("Install selected apps ({0})"), 0), new AsyncRelayCommand(() => InstallAsync(SelectedIds())),
            IsPrimary: true, icon: "icon:action.download");
        Actions.Add(_cancel);
        Actions.Add(new(Localizer.T("XML preview"), new RelayCommand(() => OpenPreview?.Invoke())));
        Actions.Add(_install);
        if (actions.Download is not null)
            DownloadCommand = new AsyncRelayCommand(DownloadSelectedAsync);
        EditOptionsCommand = new RelayCommand(() => OpenSettings?.Invoke());
        RefreshCommand = new RelayCommand(Refresh);
        ProvisionOdtCommand = new AsyncRelayCommand(ProvisionOdtAsync, () => !IsBusy && _actions.ProvisionOdt is not null);
        OfferAdditionalLanguages();
        foreach (var option in AdditionalLanguages)
            option.PropertyChanged += (_, _) => SelectionChanged();
        RemoveOfficeCommand = new AsyncRelayCommand(RemoveOfficeAsync, () => CanRemoveOffice);
        SelectAllCommand = new RelayCommand(() => SetSelected(SuiteRows, true));
        ClearSelectionCommand = new RelayCommand(() => SetSelected(_apps, false));
        VisibleItems.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SuiteRows));
            OnPropertyChanged(nameof(ExtraRows));
            OnPropertyChanged(nameof(HasSuiteRows));
            OnPropertyChanged(nameof(HasExtraRows));
        };
        _ready = true;
        PublishApps();
    }

    private readonly ExtensionAction _cancel;
    private readonly ExtensionAction _install;
    private readonly bool _ready;
    private List<OfficeRow> _apps = [];
    private OfficeInstallation? _installed;

    /// <summary>Seletor de pasta do download offline, ligado pela view.</summary>
    public Func<Task<string?>>? PickDownloadFolder { get; set; }

    /// <summary>Seletor de arquivo, ligado pela view.</summary>
    public Func<Task<string?>>? PickExportPath { get; set; }

    public IRelayCommand EditOptionsCommand { get; }

    /// <summary>Abre a prévia do configuration.xml, ligada pela view.</summary>
    public Action? OpenPreview { get; set; }

    /// <summary>Download offline; nulo quando o motor não o oferece.</summary>
    public IAsyncRelayCommand? DownloadCommand { get; }

    public IRelayCommand RefreshCommand { get; }

    /// <summary>Confirmação da remoção, ligada pela view; sem ela nada é removido.</summary>
    public Func<string, Task<bool>>? ConfirmRemoval { get; set; }

    public IAsyncRelayCommand RemoveOfficeCommand { get; }

    /// <summary>Vai direto para a limpeza com o GetHelpCmd; vale também para restos que a detecção não vê.</summary>
    [ObservableProperty]
    private bool _aggressiveRemoval;

    public bool CanRemoveOffice => !IsBusy && _actions.Uninstall is not null && (_installed is not null || AggressiveRemoval);

    partial void OnAggressiveRemovalChanged(bool value) => RemovalChanged();

    private void RemovalChanged()
    {
        OnPropertyChanged(nameof(CanRemoveOffice));
        RemoveOfficeCommand.NotifyCanExecuteChanged();
    }

    private async Task RemoveOfficeAsync()
    {
        if (!CanRemoveOffice || _actions.Uninstall is not { } uninstall || ConfirmRemoval is not { } confirm)
            return;

        var aggressive = AggressiveRemoval;
        var message = Localizer.T("Office will be removed from this computer. Close the Office programs before continuing.");
        if (aggressive)
            message += " " + Localizer.T("The complete cleanup removes every Office version and its settings.");
        if (!await confirm(message))
            return;

        using var cancellation = new CancellationTokenSource();
        _running = cancellation;
        IsBusy = true;
        StatusMessage = Localizer.T("Removing Office…");
        var progress = new Progress<OperationProgress>(step =>
        {
            if (IsBusy && step.Message is { } text)
                StatusMessage = text;
        });
        string outcome;
        var removed = false;
        try
        {
            var result = await uninstall(aggressive, progress, cancellation.Token);
            removed = result.IsSuccess;
            outcome = result.Message ?? Localizer.T("Office removed.");
        }
        catch (OperationCanceledException)
        {
            outcome = Localizer.T("Operation canceled.");
        }
        finally
        {
            IsBusy = false;
            _running = null;
        }

        StatusMessage = outcome;
        await RefreshUntilAsync(() => !removed || _installed is null);
    }

    /// <summary>Espera entre as releituras; trocada nos testes.</summary>
    public Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

    /// <summary>
    /// Relê o computador depois de instalar ou remover. O Click-to-Run pode devolver o controle antes de terminar
    /// de gravar o registro: insiste por um tempo até o estado esperado aparecer.
    /// </summary>
    private async Task RefreshUntilAsync(Func<bool> settled)
    {
        Refresh();
        for (var attempt = 0; attempt < 15 && _actions.Detect is not null && !IsBusy && !settled(); attempt++)
        {
            await Delay(TimeSpan.FromSeconds(2));
            Refresh();
        }
    }

    /// <summary>Todos os aplicativos do painel "Neste computador", sem o filtro da busca.</summary>
    public IReadOnlyList<OfficeRow> ComputerRows => _apps;

    public string InstalledCountText =>
        string.Format(Localizer.T("{0} of {1} installed"), _apps.Count(row => row.IsInstalled), _apps.Count);

    public string AdvancedHint { get; } = Localizer.T("Additional languages, version, migration and licensing");

    public string OdtBadgeText => IsOdtAvailable ? Localizer.T("ODT ready") : Localizer.T("ODT not found");

    public StatusBadgeSeverity OdtBadgeTone => IsOdtAvailable ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Info;

    public bool HasInstalledOffice => _installed is not null;

    /// <summary>Linha do topo: o Office encontrado neste computador e a versão.</summary>
    public string InstalledSummary => _installed is not { } office
        ? Localizer.T("No Office Click-to-Run was found on this computer.")
        : string.Join(", ", office.ProductIds.Select(ProductName)) + (office.Version.Length > 0 ? $"  •  v{office.Version}" : "");

    public string SuiteTitle => string.Format(Localizer.T("{0} apps"), ProductName(SelectedProduct.Value));

    public IReadOnlyList<OfficeRow> SuiteRows => [.. VisibleItems.OfType<OfficeRow>().Where(row => !row.IsExtra)];

    public IReadOnlyList<OfficeRow> ExtraRows => [.. VisibleItems.OfType<OfficeRow>().Where(row => row.IsExtra)];

    public bool HasSuiteRows => SuiteRows.Count > 0;

    public bool HasExtraRows => ExtraRows.Count > 0;

    public string SelectedCountText => string.Format(Localizer.T("{0} selected"), SelectedIds().Count);

    public IRelayCommand SelectAllCommand { get; }

    public IRelayCommand ClearSelectionCommand { get; }

    private static void SetSelected(IReadOnlyList<OfficeRow> rows, bool selected)
    {
        foreach (var row in rows)
            row.IsSelected = selected;
    }

    /// <summary>O <c>configuration.xml</c> que será usado, com a chave do produto mascarada.</summary>
    public string ConfigurationXml
    {
        get
        {
            var plans = BuildPlans(SelectedIds());
            return plans.Count == 0
                ? Localizer.T("Select at least one app to see the configuration.xml.")
                : string.Join(Environment.NewLine + Environment.NewLine,
                    plans.Select(plan => OfficeConfigurationBuilder.Build(plan) is var xml && xml.IsSuccess
                        ? MaskKey(xml.Value!, plan.PidKey)
                        : xml.Message));
        }
    }

    /// <summary>Há ao menos um plano e o builder aceita todos.</summary>
    public bool IsXmlValid => BuildPlans(SelectedIds()) is { Count: > 0 } plans
        && plans.All(plan => OfficeConfigurationBuilder.Build(plan).IsSuccess);

    public string XmlBadgeText => IsXmlValid ? Localizer.T("Valid for ODT") : Localizer.T("Invalid configuration");

    public StatusBadgeSeverity XmlBadgeTone => IsXmlValid ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Error;

    public string XmlLineNumbers => string.Join('\n', Enumerable.Range(1, ConfigurationXml.Split('\n').Length));

    /// <summary>Texto para a área de transferência: o mesmo da prévia, sem a chave do produto.</summary>
    public string CopiedXmlMessage => PidKey.Trim().Length > 0
        ? Localizer.T("XML copied. The product key stays masked; use Export XML for the complete file.")
        : Localizer.T("XML copied.");

    public IAsyncRelayCommand ExportCommand => _export ??= new AsyncRelayCommand(ExportSelectedAsync);

    private AsyncRelayCommand? _export;

    public string ComputerDetails => _installed is not { } office
        ? Localizer.T("No Office Click-to-Run was found on this computer.")
        : string.Join(Environment.NewLine,
            string.Format(Localizer.T("Products: {0}"), string.Join(", ", office.ProductIds.Select(ProductName))),
            string.Format(Localizer.T("Version: {0}"), office.Version),
            string.Format(Localizer.T("Channel: {0}"), office.Channel.Length > 0 ? ChannelName(office.Channel) : Localizer.T("unidentified")),
            string.Format(Localizer.T("Architecture: {0} bits"), office.Architecture),
            string.Format(Localizer.T("Language: {0}"), LanguageName(office.Language)))
            + string.Concat(office.Products.Where(product => product.ExcludedApps.Count > 0).Select(product =>
                Environment.NewLine + string.Format(Localizer.T("{0} without: {1}"),
                    ProductName(product.ProductId), string.Join(", ", product.ExcludedApps))));

    /// <summary>O usuário marcou ou desmarcou algo: o que vem marcado do Office já instalado não é escolha dele.</summary>
    public bool HasUserSelection { get; private set; }

    private bool _preselecting;

    /// <summary>Um <c>configuration.xml</c> por plano dos aplicativos marcados, na ordem da instalação.</summary>
    public OperationResult<IReadOnlyList<string>> BuildConfigurationXmls()
    {
        var files = new List<string>();
        foreach (var plan in BuildPlans(SelectedIds()))
        {
            var xml = OfficeConfigurationBuilder.Build(plan);
            if (!xml.IsSuccess || xml.Value is null)
                return OperationResults.Fail<IReadOnlyList<string>>(xml.ErrorCode, xml.Message ?? Localizer.T("Invalid Office configuration."));

            files.Add(xml.Value);
        }

        return OperationResults.Ok<IReadOnlyList<string>>(files);
    }

    /// <summary>Lê o Office instalado e marca o que já está nele, para uma instalação não removê-lo.</summary>
    public void Refresh()
    {
        var first = _installed is null;
        _installed = _actions.Detect?.Invoke();
        CheckOdt();

        // Produto ainda no padrão de fábrica: passa a ser o que a máquina já tem.
        if (first && SelectedProduct.Value == new OfficeSettings().Product
            && _installed?.SuiteProductIds.FirstOrDefault(id => Products.Any(p => p.Value == id)) is { } product)
            SelectedProduct = Pick(Products, product);

        PublishApps();
        if (first && _installed is not null)
        {
            _preselecting = true;
            foreach (var row in _apps.Where(row => _installed.HasApp((string)row.Source!)))
                row.IsSelected = true;
            _preselecting = false;
        }

        OnPropertyChanged(nameof(VersionChoices));
        OnPropertyChanged(nameof(SelectedVersion));
        OnPropertyChanged(nameof(ComputerDetails));
        OnPropertyChanged(nameof(InstalledSummary));
        OnPropertyChanged(nameof(HasInstalledOffice));
        RemovalChanged();
    }

    public IReadOnlyList<string> SelectedIds() => [.. _apps.Where(row => row.IsSelected).Select(row => (string)row.Source!)];

    public IReadOnlyList<string> SelectedNames() => [.. _apps.Where(row => row.IsSelected).Select(row => row.Title)];

    public object? ImageOf(string name) => _apps.FirstOrDefault(row => row.Title == name)?.Image;

    partial void OnSelectedProductChanged(OfficeChoice value) => PublishApps();

    partial void OnSelectedChannelChanged(OfficeChoice value) => PublishApps();

    partial void OnSelectedArchitectureChanged(OfficeChoice value) => SelectionChanged();

    partial void OnSelectedLanguageChanged(OfficeChoice value)
    {
        OfferAdditionalLanguages();
        SelectionChanged();
    }

    private void OfferAdditionalLanguages()
    {
        foreach (var option in AdditionalLanguages)
            option.IsOffered = option.Value != SelectedLanguage.Value;
    }

    partial void OnRemoveMsiChanged(bool value) => SelectionChanged();

    partial void OnUpdatesEnabledChanged(bool value) => SelectionChanged();

    private void PublishApps()
    {
        // Durante a construção ainda falta o resto do estado.
        if (!_ready)
            return;

        var selected = SelectedIds();
        _apps =
        [
            .. AvailableApps().Select(app =>
            {
                var row = new OfficeRow
                {
                    Source = app.Id,
                    Title = app.Name,
                    ShortTitle = app.ProductId is null ? app.Name : app.Id,
                    ShowSelection = true,
                    IsExtra = app.ProductId is not null,
                    IsSelected = selected.Contains(app.Id),
                };
                Describe(row, app);
                _ = LoadIconAsync(row, app.Id);
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(ExtensionItemViewModel.IsSelected))
                        return;
                    HasUserSelection |= !_preselecting;
                    Describe(row, app);
                    SelectionChanged();
                };
                return row;
            }),
        ];
        SetItems(_apps);
        OnPropertyChanged(nameof(ComputerRows));
        OnPropertyChanged(nameof(InstalledCountText));
        OnPropertyChanged(nameof(SuiteTitle));
        SelectionChanged();
    }

    /// <summary>Arquivo do aplicativo no CDN; nulo para um aplicativo desconhecido.</summary>
    public static string? IconFile(string app) => app switch
    {
        "Word" or "Excel" or "PowerPoint" or "Outlook" or "OneNote" or "Access" or "Teams" or "OneDrive" =>
            $"office/media/{app.ToLowerInvariant()}.png",
        "Publisher" or "Visio" or "Project" => $"office/media/{app.ToLowerInvariant()}-normalized.png",
        _ => null,
    };

    private static async Task LoadIconAsync(OfficeRow row, string app)
    {
        if (PackageIcons.Current is { } icons && IconFile(app) is { } file)
            row.Image = await icons.LoadFileAsync(file);
    }

    private void Describe(OfficeRow row, OfficeApp app)
    {
        var installed = _installed?.HasApp(app.Id) == true;
        row.Subtitle = app.ProductId is not null
            ? Localizer.T("Optional")
            : $"{ProductName(SelectedProduct.Value)}  •  {ChannelName(ChannelFor(SelectedProduct.Value))}";
        if (app.ProductId is null && installed && _installed!.Version.Length > 0)
            row.Subtitle += $"  •  v{_installed.Version}";
        row.IsInstalled = installed;
        row.StatusText = installed ? Localizer.T("Installed") : Localizer.T("Not installed");
        row.StatusTone = installed ? StatusBadgeSeverity.Success : StatusBadgeSeverity.Info;
        row.IsNotChosen = !installed;
    }

    private void SelectionChanged()
    {
        if (!_ready)
            return;

        _install.Label = string.Format(Localizer.T("Install selected apps ({0})"), SelectedIds().Count);
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(ConfigurationXml));
    }

    private static string ProductName(string productId) => productId switch
    {
        "O365ProPlusRetail" => "Microsoft 365",
        "ProPlus2024Volume" => "Office LTSC 2024",
        "ProPlus2021Volume" => "Office LTSC 2021",
        _ => OfficeCatalog.Products.FirstOrDefault(p => p.ProductId == productId)?.DisplayName ?? productId,
    };

    private string ChannelName(string channel) =>
        Channels.FirstOrDefault(choice => choice.Value == channel)?.Label ?? channel;

    private static string LanguageName(string language) => language.ToLowerInvariant() switch
    {
        "pt-br" => Localizer.T("Portuguese (BR)"),
        "en-us" => Localizer.T("English (US)"),
        "matchos" => Localizer.T("Windows language"),
        _ => language,
    };

    private async Task ExportSelectedAsync()
    {
        if (SelectedIds() is { Count: > 0 } ids && PickExportPath is not null && await PickExportPath() is { } path)
            await ExportAsync(ids, path);
    }

    private static readonly OfficeApp[] SeparateApps =
    [
        new("Visio", "Visio Professional 2024", "VisioPro2024Volume"),
        new("Project", "Project Professional 2024", "ProjectPro2024Volume"),
    ];

    public IReadOnlyList<OfficeChoice> Products { get; }

    [ObservableProperty]
    private OfficeChoice _selectedProduct;

    public IReadOnlyList<OfficeChoice> Architectures { get; } = [new("64", "64 bits (x64)"), new("32", "32 bits (x86)")];

    public IReadOnlyList<OfficeChoice> Channels { get; } =
    [
        new("", Localizer.T("Automatic (per product)")),
        new("Current", Localizer.T("Current channel")),
        new("MonthlyEnterprise", Localizer.T("Monthly Enterprise channel")),
        new("SemiAnnual", Localizer.T("Semi-Annual Enterprise channel")),
        new("PerpetualVL2024", "LTSC 2024"),
        new("PerpetualVL2021", "LTSC 2021"),
    ];

    public IReadOnlyList<OfficeChoice> Languages { get; } =
        [new("pt-br", Localizer.T("Portuguese (Brazil)")), new("en-us", Localizer.T("English (United States)")), new("MatchOS", Localizer.T("Same as Windows"))];

    public IRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand ProvisionOdtCommand { get; }

    public IReadOnlyList<OfficeLanguageOption> AdditionalLanguages { get; } =
    [
        new("pt-br", Localizer.T("Portuguese (Brazil)")), new("en-us", Localizer.T("English (United States)")),
        new("es-es", Localizer.T("Spanish")), new("fr-fr", Localizer.T("French")),
        new("de-de", Localizer.T("German")), new("it-it", Localizer.T("Italian")),
    ];

    public IReadOnlyList<OfficeChoice> DisplayLevels { get; } =
        [new("None", Localizer.T("Silent")), new("Full", Localizer.T("Show the installer"))];

    [ObservableProperty]
    private string _version = "";

    [ObservableProperty]
    private bool _migrateArch;

    [ObservableProperty]
    private string _updatePath = "";

    [ObservableProperty]
    private OfficeChoice? _displayLevel;

    [ObservableProperty]
    private bool _forceShutdown;

    [ObservableProperty]
    private bool _pinTaskbarIcons;

    [ObservableProperty]
    private bool _sharedLicensing;

    [ObservableProperty]
    private bool _autoActivate;

    [ObservableProperty]
    private string _pidKey = "";

    [ObservableProperty]
    private string _odtStatus = "";

    [ObservableProperty]
    private bool _isOdtAvailable;

    partial void OnVersionChanged(string value)
    {
        OnPropertyChanged(nameof(VersionChoices));
        OnPropertyChanged(nameof(SelectedVersion));
        SelectionChanged();
    }

    /// <summary>Só seleção, sem texto livre: a mais recente, a build já instalada e a que já estiver escolhida.</summary>
    public IReadOnlyList<OfficeChoice> VersionChoices =>
    [
        new("", Localizer.T("Latest version")),
        .. new[] { _installed?.Version ?? "", Version }.Where(v => v.Length > 0).Distinct().Select(v => new OfficeChoice(v, v)),
    ];

    public OfficeChoice? SelectedVersion
    {
        get => Pick(VersionChoices, Version);
        set
        {
            // O ComboBox manda nulo enquanto a lista é trocada.
            if (value is not null)
                Version = value.Value;
        }
    }

    public OfficeAdvancedOptions CaptureAdvanced() => new()
    {
        AdditionalLanguages = [.. AdditionalLanguages.Where(option => option.IsSelected).Select(option => option.Value)],
        Version = Version,
        MigrateArch = MigrateArch,
        UpdatePath = UpdatePath,
        RemoveMsi = RemoveMsi,
        ForceShutdown = ForceShutdown,
        PinTaskbarIcons = PinTaskbarIcons,
        PidKey = PidKey,
        AutoActivate = AutoActivate,
        SharedLicensing = SharedLicensing,
    };

    public void ApplyAdvanced(OfficeAdvancedOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var language in AdditionalLanguages)
            language.IsSelected = options.AdditionalLanguages.Contains(language.Value);
        Version = options.Version;
        MigrateArch = options.MigrateArch;
        UpdatePath = options.UpdatePath;
        RemoveMsi = options.RemoveMsi;
        ForceShutdown = options.ForceShutdown;
        PinTaskbarIcons = options.PinTaskbarIcons;
        PidKey = options.PidKey;
        AutoActivate = options.AutoActivate;
        SharedLicensing = options.SharedLicensing;
    }

    /// <summary>"Restaurar padrões" do modal; a origem do ODT volta à das variáveis de ambiente.</summary>
    public void RestoreAdvancedDefaults()
    {
        ApplyAdvanced(new OfficeAdvancedOptions());
        ToolUrl = _defaultToolUrl;
        ToolSha256 = _defaultToolSha256;
    }

    /// <summary>Caminho do <c>setup.exe</c> encontrado; vazio sem ODT.</summary>
    [ObservableProperty]
    private string _odtPath = "";

    public string UpdatePathHint { get; } = Localizer.T("\\\\server\\office or local path");

    public string OdtDetailText => IsOdtAvailable ? Localizer.T("Available and ready to use") : Localizer.T("ODT not found");

    partial void OnMigrateArchChanged(bool value) => SelectionChanged();

    partial void OnUpdatePathChanged(string value) => SelectionChanged();

    partial void OnDisplayLevelChanged(OfficeChoice? value) => SelectionChanged();

    partial void OnForceShutdownChanged(bool value) => SelectionChanged();

    partial void OnPinTaskbarIconsChanged(bool value) => SelectionChanged();

    partial void OnSharedLicensingChanged(bool value) => SelectionChanged();

    partial void OnAutoActivateChanged(bool value) => SelectionChanged();

    partial void OnPidKeyChanged(string value) => SelectionChanged();

    private void CheckOdt() => ShowOdt(_actions.LocateOdt?.Invoke());

    private void ShowOdt(OdtInstallation? odt)
    {
        IsOdtAvailable = odt is not null;
        OdtPath = odt?.SetupPath ?? "";
        OnPropertyChanged(nameof(OdtDetailText));
        OnPropertyChanged(nameof(OdtBadgeText));
        OnPropertyChanged(nameof(OdtBadgeTone));
        OdtStatus = odt is null
            ? Localizer.T("Office Deployment Tool not found. It is installed via WinGet when needed.")
            : string.Format(Localizer.T("Office Deployment Tool available at {0}."), odt.SetupPath);
    }

    private async Task ProvisionOdtAsync()
    {
        if (_actions.ProvisionOdt is not { } provision)
            return;

        using var cancellation = new CancellationTokenSource();
        _running = cancellation;
        IsBusy = true;
        StatusMessage = Localizer.T("Installing the Office Deployment Tool…");
        try
        {
            var result = await provision(new Progress<OperationProgress>(), cancellation.Token);
            ShowOdt(result.Value);
            StatusMessage = result.Value is null ? result.Message ?? OdtStatus : OdtStatus;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Localizer.T("Operation canceled.");
        }
        finally
        {
            IsBusy = false;
            _running = null;
        }
    }

    private static string MaskKey(string xml, string? key) =>
        key is null ? xml : xml.Replace(key, "*****-*****-*****-*****-*****", StringComparison.OrdinalIgnoreCase);

    private async Task DownloadSelectedAsync()
    {
        if (SelectedIds() is { Count: > 0 } ids && PickDownloadFolder is not null && await PickDownloadFolder() is { } folder)
            await DownloadAsync(ids, folder);
    }

    /// <summary>Baixa os arquivos de instalação para uma pasta, sem instalar.</summary>
    public async Task DownloadAsync(IReadOnlyList<string> appIds, string folder)
    {
        var plans = BuildPlans(appIds);
        if (IsBusy || _actions.Download is not { } download || plans.Count == 0 || !Validate(plans) || !TryTool(out var tool))
            return;

        await RunAsync(Localizer.T("Downloading Office…"), string.Format(Localizer.T("Office files saved to {0}."), folder), plans,
            (plan, progress, ct) => download(tool, plan, folder, progress, ct));
        CheckOdt();
    }

    private bool Validate(IReadOnlyList<OfficeDeploymentPlan> plans)
    {
        var invalid = plans.Select(plan => OfficeConfigurationBuilder.Build(plan)).FirstOrDefault(xml => !xml.IsSuccess);
        if (invalid is null)
            return true;

        StatusMessage = invalid.Message ?? Localizer.T("Invalid Office configuration.");
        return false;
    }

    [ObservableProperty]
    private OfficeChoice _selectedArchitecture;

    [ObservableProperty]
    private OfficeChoice _selectedChannel;

    [ObservableProperty]
    private OfficeChoice _selectedLanguage;

    [ObservableProperty]
    private bool _removeMsi;

    [ObservableProperty]
    private bool _updatesEnabled = true;

    [ObservableProperty]
    private string _toolUrl;

    [ObservableProperty]
    private string _toolSha256;

    protected override void OnBusyChanged(bool value)
    {
        _cancel.IsVisible = value;
        CancelCommand.NotifyCanExecuteChanged();
        ProvisionOdtCommand.NotifyCanExecuteChanged();
        RemovalChanged();
    }

    public void Load(OfficeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SelectedProduct = Pick(Products, settings.Product);
        SelectedArchitecture = Pick(Architectures, settings.Architecture);
        SelectedChannel = Pick(Channels, settings.Channel);
        SelectedLanguage = Pick(Languages, settings.Language);
        RemoveMsi = settings.RemoveMsi;
        UpdatesEnabled = settings.UpdatesEnabled;
        ToolUrl = settings.ToolUrl.Length > 0 ? settings.ToolUrl : _defaultToolUrl;
        ToolSha256 = settings.ToolSha256.Length > 0 ? settings.ToolSha256 : _defaultToolSha256;
    }

    public OfficeSettings ToSettings() => new()
    {
        Product = SelectedProduct.Value,
        Architecture = SelectedArchitecture.Value,
        Channel = SelectedChannel.Value,
        Language = SelectedLanguage.Value,
        RemoveMsi = RemoveMsi,
        UpdatesEnabled = UpdatesEnabled,
        // O que veio das variáveis de ambiente não é gravado: elas continuam valendo se mudarem.
        ToolUrl = ToolUrl.Trim() == _defaultToolUrl ? "" : ToolUrl.Trim(),
        ToolSha256 = ToolSha256.Trim() == _defaultToolSha256 ? "" : ToolSha256.Trim(),
    };

    /// <summary>Canal que vale para o produto: o escolhido ou, no automático, o do próprio produto.</summary>
    public string ChannelFor(string productId) =>
        SelectedChannel.Value.Length > 0 ? SelectedChannel.Value : OfficeCatalog.DefaultChannel(productId);

    /// <summary>Linhas da página: os aplicativos que o produto escolhido traz, mais Visio e Project.</summary>
    public IReadOnlyList<OfficeApp> AvailableApps() =>
    [
        .. OfficeCatalog.Apps.Where(app => Includes(SelectedProduct.Value, app))
            // OneNote antes do Outlook, como na referência visual.
            .OrderBy(app => app == "Outlook" ? 4.5 : OfficeCatalog.Apps.ToList().IndexOf(app))
            .Select(app => new OfficeApp(app, app == "Teams" ? "Microsoft Teams" : app)),
        .. SeparateApps,
    ];

    /// <summary>
    /// Um plano por produto: a suíte escolhida só com os aplicativos pedidos e, à parte, Visio e Project.
    /// </summary>
    public IReadOnlyList<OfficeDeploymentPlan> BuildPlans(IReadOnlyList<string> appIds)
    {
        ArgumentNullException.ThrowIfNull(appIds);
        var plans = new List<OfficeDeploymentPlan>();
        if (appIds.Any(OfficeCatalog.Apps.Contains))
        {
            plans.Add(Plan(SelectedProduct.Value, [.. OfficeCatalog.Apps.Where(app => !appIds.Contains(app))]) with
            {
                PidKey = PidKey.Trim() is { Length: > 0 } key ? key.ToUpperInvariant() : null,
            });
        }

        // Um <Add> tem um só canal: produtos do mesmo canal vão juntos; os demais ganham o próprio XML.
        foreach (var app in SeparateApps.Where(app => appIds.Contains(app.Id)))
        {
            var plan = Plan(app.ProductId!, []);
            var index = plans.FindIndex(p => p.Channel == plan.Channel);
            if (index < 0)
                plans.Add(plan);
            else
                plans[index] = plans[index] with
                {
                    AdditionalProducts = [.. plans[index].AdditionalProducts, new OfficeProduct(app.ProductId!)],
                };
        }

        return plans;
    }

    /// <summary>Instala com uma única confirmação; para na primeira falha.</summary>
    public async Task InstallAsync(IReadOnlyList<string> appIds)
    {
        var plans = BuildPlans(appIds);
        if (IsBusy || plans.Count == 0 || !Validate(plans) || !TryTool(out var tool))
            return;

        var warning = appIds.Any(OfficeCatalog.Apps.Contains)
            ? " " + string.Format(Localizer.T("For {0} only the chosen apps are installed; the others, if already installed, are removed."), SelectedProduct.Label)
            : "";
        if (!await _confirmInstall(
                string.Format(Localizer.T("{0} will be installed now, silently.{1} Close the Office programs before continuing."), string.Join(", ", appIds), warning)))
            return;

        var installed = await RunAsync(Localizer.T("Installing Office…"), Localizer.T("Office installed."), plans,
            (plan, progress, ct) => _actions.Install(tool, plan, progress, ct));
        await RefreshUntilAsync(() => !installed || appIds.All(app => _installed?.HasApp(app) == true));
    }

    public async Task ExportAsync(IReadOnlyList<string> appIds, string path)
    {
        var plans = BuildPlans(appIds);
        if (plans.Count != 1)
        {
            StatusMessage = Localizer.T("The configuration.xml describes one product: select only suite apps, only Visio or only Project.");
            return;
        }

        var xml = OfficeConfigurationBuilder.Build(plans[0]);
        if (!xml.IsSuccess || xml.Value is null)
        {
            StatusMessage = xml.Message ?? Localizer.T("Invalid Office configuration.");
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, xml.Value);
            StatusMessage = string.Format(Localizer.T("Configuration saved to {0}."), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = string.Format(Localizer.T("Could not write the file: {0}"), ex.Message);
        }
    }

    private OfficeDeploymentPlan Plan(string productId, IReadOnlyList<string> excluded) => new(
        productId,
        [SelectedLanguage.Value, .. AdditionalLanguages
            .Where(option => option.IsSelected && option.Value != SelectedLanguage.Value).Select(option => option.Value)],
        excluded,
        // O canal escolhido vale para a suíte; Visio e Project têm o próprio.
        IsSuite(productId) ? ChannelFor(productId) : OfficeCatalog.DefaultChannel(productId),
        SelectedArchitecture.Value,
        RemoveMsi,
        UpdatesEnabled)
    {
        Version = Optional(Version),
        MigrateArch = MigrateArch,
        UpdatePath = Optional(UpdatePath),
        DisplayLevel = DisplayLevel?.Value ?? "None",
        ForceAppShutdown = ForceShutdown,
        PinIconsToTaskbar = PinTaskbarIcons,
        SharedComputerLicensing = SharedLicensing,
        AutoActivate = AutoActivate,
    };

    private static string? Optional(string value) => value.Trim() is { Length: > 0 } text ? text : null;

    private static bool IsSuite(string productId) => SeparateApps.All(app => app.ProductId != productId);

    // O que cada suíte não traz (excluir um aplicativo ausente no XML não faz mal).
    private static bool Includes(string productId, string app) => productId switch
    {
        "HomeBusiness2024Retail" => app is not ("Access" or "Publisher" or "Teams"),
        "ProPlus2024Volume" => app != "Publisher",
        _ => true,
    };

    private static OfficeChoice Pick(IReadOnlyList<OfficeChoice> choices, string value) =>
        choices.FirstOrDefault(choice => choice.Value == value) ?? choices[0];

    // Sem origem informada, o motor usa o ODT instalado; uma origem pela metade é erro.
    private bool TryTool(out OfficeDeploymentToolSource? tool)
    {
        tool = null;
        var address = ToolUrl.Trim();
        var hash = ToolSha256.Trim();
        if (address.Length == 0 && hash.Length == 0)
            return true;
        if (Uri.TryCreate(address, UriKind.Absolute, out var url) && hash.Length > 0)
        {
            tool = new OfficeDeploymentToolSource(url, hash);
            return true;
        }

        StatusMessage = Localizer.T("Set both WINPROVISION_ODT_URL and WINPROVISION_ODT_SHA256, or neither.");
        return false;
    }

    private async Task<bool> RunAsync(
        string starting,
        string succeeded,
        IReadOnlyList<OfficeDeploymentPlan> plans,
        Func<OfficeDeploymentPlan, IProgress<OperationProgress>, CancellationToken, Task<OperationResult>> action)
    {
        using var cancellation = new CancellationTokenSource();
        _running = cancellation;
        IsBusy = true;
        StatusMessage = starting;
        var progress = new Progress<OperationProgress>(step =>
        {
            // Progress<T> entrega depois: um aviso atrasado não pode apagar o resultado final.
            if (IsBusy && step.Message is { } message)
                StatusMessage = message;
        });
        var outcome = succeeded;
        var success = false;
        try
        {
            foreach (var plan in plans)
            {
                var result = await action(plan, progress, cancellation.Token);
                if (!result.IsSuccess)
                {
                    outcome = result.Message ?? Localizer.T("The Office operation failed.");
                    break;
                }
            }

            success = outcome == succeeded;
        }
        catch (OperationCanceledException)
        {
            outcome = Localizer.T("Operation canceled.");
        }
        finally
        {
            IsBusy = false;
            _running = null;
        }

        StatusMessage = outcome;
        return success;
    }
}
