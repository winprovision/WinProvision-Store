using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Packages;
using WinProvision.Contracts.Provisioning;
using WinProvision.Engine.Base.Bundles;
using WinProvision.Extensions.OfflinePackage;
using WinProvision.Orchestration;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.AppModule;

/// <summary>De onde vem o perfil aplicado junto com a coleção na aba Programas.</summary>
public enum AppProfileSource
{
    FromSettingsTab,
    None,
    CustomFile,
}

/// <summary>Uma etiqueta de programa: nome e, se houver, o ícone.</summary>
public sealed record ProgramChip(string Name, object? Image);

/// <summary>Item de escolha da origem do perfil na aba Programas.</summary>
public sealed record AppProfileSourceOption(AppProfileSource Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// A aba Programas: leva a coleção aberta no app (ou a de um arquivo), um <c>office.xml</c> e o perfil a aplicar junto (por padrão, o da aba
/// Configurações); aplica neste PC ou monta a pasta <c>WinProvision\App\</c> para levar a outra máquina.
/// </summary>
public sealed partial class AppViewModel(
    MultiProviderOrchestrator orchestrator,
    Func<string?, IReadOnlyList<string>, string?, CancellationToken, Task<OperationResult>> apply) : ObservableObject
{
    private const int MaxBundleBytes = 16 * 1024 * 1024;

    private int _packageCount;

    public IReadOnlyList<AppProfileSourceOption> ProfileSources { get; } =
    [
        new(AppProfileSource.FromSettingsTab, Localizer.T("Use profile from Settings tab")),
        new(AppProfileSource.None, Localizer.T("Do not apply a profile")),
        new(AppProfileSource.CustomFile, Localizer.T("Choose another JSON file...")),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileText), nameof(IsCustomProfileSource), nameof(IsUsingSettingsProfile), nameof(HasEffectiveProfile))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(ExportOnlineCommand), nameof(RemoveProfileCommand))]
    private AppProfileSourceOption? _selectedProfileSource;

    partial void OnSelectedProfileSourceChanged(AppProfileSourceOption? value)
    {
        if (value is null)
            return;

        if (value.Value == AppProfileSource.None)
            ProfilePath = null;
        else if (value.Value == AppProfileSource.FromSettingsTab)
            ProfilePath = null;

        ProfileSourceChanged?.Invoke();
    }

    public event Action? ProfileSourceChanged;

    /// <summary>Ligados pelo hub para usar o perfil aberto na aba Configurações (Q4).</summary>
    public Func<string?>? GetSettingsProfilePath { get; set; }
    public Func<string>? GetSettingsProfileName { get; set; }
    public Func<bool>? HasSettingsProfileChanges { get; set; }

    /// <summary>A coleção aberta na página Coleções: quantos pacotes ela leva e o <c>.ubundle</c> dela.</summary>
    public Func<int>? GetAppCollectionCount { get; set; }
    public Func<IReadOnlyList<string>>? GetAppCollectionNames { get; set; }
    public Func<IReadOnlyList<string>>? GetAppOfficeNames { get; set; }
    public Func<byte[]>? SerializeAppCollection { get; set; }

    /// <summary>A coleção do app foi tirada daqui; ela continua aberta na página Coleções.</summary>
    private bool _excludeAppCollection;

    private int AppPackageCount => GetAppCollectionCount?.Invoke() ?? 0;

    /// <summary>Quantos nomes aparecem nas etiquetas antes do "+N".</summary>
    private const int ChipLimit = 12;

    /// <summary>Os programas da coleção do app; de um arquivo escolhido aparece só o nome do arquivo.</summary>
    public IReadOnlyList<ProgramChip> CollectionChips => UsesAppCollection ? Chips(GetAppCollectionNames) : [];

    public IReadOnlyList<ProgramChip> OfficeChips => UsesAppOffice ? Chips(GetAppOfficeNames) : [];

    public bool HasCollectionChips => CollectionChips.Count > 0;

    public bool HasOfficeChips => OfficeChips.Count > 0;

    private IReadOnlyList<ProgramChip> Chips(Func<IReadOnlyList<string>>? source)
    {
        if (source?.Invoke() is not { } names)
            return [];

        List<ProgramChip> chips = [.. names.Take(ChipLimit).Select(name => new ProgramChip(name, GetChipImage?.Invoke(name)))];
        if (names.Count > ChipLimit)
            chips.Add(new($"+{names.Count - ChipLimit}", null));
        return chips;
    }

    /// <summary>Ícone de um programa ou aplicativo do Office, quando já foi obtido.</summary>
    public Func<string, object?>? GetChipImage { get; set; }

    /// <summary>O texto do cartão "Aplicação local".</summary>
    public string ApplyText => string.Format(Localizer.T("Installs what is chosen here ({0}) and applies the selected profile directly on this computer, without generating media."), ProgramsSummary);

    private void RaiseChips()
    {
        OnPropertyChanged(nameof(CollectionChips));
        OnPropertyChanged(nameof(HasCollectionChips));
        OnPropertyChanged(nameof(OfficeChips));
        OnPropertyChanged(nameof(HasOfficeChips));
        OnPropertyChanged(nameof(ApplyText));
    }

    partial void OnCollectionPathChanged(string? value) => RaiseChips();

    partial void OnOfficePathChanged(string? value) => RaiseChips();

    /// <summary>Sem arquivo escolhido, vale a coleção do app.</summary>
    public bool UsesAppCollection => CollectionPath is null && !_excludeAppCollection && AppPackageCount > 0;

    public bool CanUseAppCollection => (CollectionPath is not null || _excludeAppCollection) && AppPackageCount > 0;

    /// <summary>A seleção da página Office: aplicativos marcados, se foi o usuário que marcou e os XMLs deles.</summary>
    public Func<int>? GetAppOfficeCount { get; set; }
    public Func<bool>? IsAppOfficeChosen { get; set; }
    public Func<OperationResult<IReadOnlyList<string>>>? BuildAppOfficeXmls { get; set; }

    /// <summary>Nulo segue a página Office; verdadeiro e falso são "usar" e "remover" pedidos aqui.</summary>
    private bool? _useAppOffice;

    private int AppOfficeCount => GetAppOfficeCount?.Invoke() ?? 0;

    public bool UsesAppOffice => OfficePath is null && AppOfficeCount > 0
        && (_useAppOffice ?? IsAppOfficeChosen?.Invoke() == true);

    public bool CanUseAppOffice => AppOfficeCount > 0 && !UsesAppOffice;

    /// <summary>Os XMLs do Office que vão junto; os da página Office são gravados em <paramref name="directory"/>.</summary>
    public OperationResult<IReadOnlyList<string>> TakeOffice(string directory)
    {
        if (!UsesAppOffice || BuildAppOfficeXmls is not { } build)
            return OperationResults.Ok<IReadOnlyList<string>>(OfficePath is { } path ? [path] : []);

        var built = build();
        if (!built.IsSuccess || built.Value is not { } files)
            return built;

        if (files.Count > ProvisioningMediaLayout.OfficeXmlFileNames.Count)
            return OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.NotSupported, Localizer.T("Invalid Office configuration."));

        Directory.CreateDirectory(directory);
        var paths = files.Zip(ProvisioningMediaLayout.OfficeXmlFileNames, (xml, name) =>
        {
            var file = Path.Combine(directory, name);
            File.WriteAllText(file, xml);
            return file;
        }).ToList();
        return OperationResults.Ok<IReadOnlyList<string>>(paths);
    }

    /// <summary>O que está configurado no app mudou.</summary>
    public void RefreshAppSources()
    {
        OnPropertyChanged(nameof(HasCollection));
        OnPropertyChanged(nameof(CanUseAppCollection));
        OnPropertyChanged(nameof(CollectionText));
        OnPropertyChanged(nameof(HasOffice));
        OnPropertyChanged(nameof(CanUseAppOffice));
        OnPropertyChanged(nameof(OfficeText));
        RaiseChips();
        RemoveOfficeCommand.NotifyCanExecuteChanged();
        UseAppOfficeCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        ExportOnlineCommand.NotifyCanExecuteChanged();
        ExportOfflineCommand.NotifyCanExecuteChanged();
        RemoveCollectionCommand.NotifyCanExecuteChanged();
        UseAppCollectionCommand.NotifyCanExecuteChanged();
    }

    /// <summary>O arquivo da coleção que vai junto; a do app é gravada em <paramref name="directory"/>.</summary>
    public string? TakeCollection(string directory)
    {
        if (!UsesAppCollection || SerializeAppCollection is not { } serialize)
            return CollectionPath;

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ProvisioningMediaLayout.OnlineCollectionFileName);
        File.WriteAllBytes(path, serialize());
        return path;
    }

    public Action? OpenOffice { get; set; }

    public bool IsCustomProfileSource => SelectedProfileSource?.Value == AppProfileSource.CustomFile;
    public bool IsUsingSettingsProfile => (SelectedProfileSource?.Value ?? AppProfileSource.FromSettingsTab) == AppProfileSource.FromSettingsTab;
    public bool HasEffectiveProfile => IsCustomProfileSource
        ? ProfilePath is not null
        : IsUsingSettingsProfile && HasSettingsProfileChanges?.Invoke() == true;

    [RelayCommand]
    private void ConfigureOffice() => OpenOffice?.Invoke();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileText), nameof(HasProfile), nameof(HasEffectiveProfile))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(ExportOnlineCommand), nameof(RemoveProfileCommand))]
    private string? _profilePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CollectionText), nameof(HasCollection), nameof(CanUseAppCollection))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(ExportOnlineCommand), nameof(ExportOfflineCommand),
        nameof(RemoveCollectionCommand), nameof(UseAppCollectionCommand))]
    private string? _collectionPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OfficeText), nameof(HasOffice), nameof(CanUseAppOffice))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(ExportOnlineCommand), nameof(ExportOfflineCommand),
        nameof(RemoveOfficeCommand), nameof(UseAppOfficeCommand))]
    private string? _officePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MsiText), nameof(HasMsi))]
    [NotifyCanExecuteChangedFor(nameof(ExportOnlineCommand), nameof(ExportOfflineCommand), nameof(RemoveMsiCommand))]
    private string? _msiPath;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickCollectionCommand), nameof(PickOfficeCommand), nameof(RemoveOfficeCommand), nameof(UseAppOfficeCommand),
        nameof(PickProfileCommand), nameof(RemoveProfileCommand), nameof(RemoveCollectionCommand), nameof(UseAppCollectionCommand), nameof(PickMsiCommand), nameof(RemoveMsiCommand), nameof(ApplyCommand), nameof(ExportOnlineCommand), nameof(ExportOfflineCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = "";

    /// <summary>Ligados pela tela: seletores de arquivo e a confirmação antes de instalar.</summary>
    public Func<string, string[], Task<string?>>? PickFile { get; set; }

    public Func<Task<string?>>? PickFolder { get; set; }

    public Func<Task<bool>>? Confirm { get; set; }

    public bool HasStatus => StatusMessage.Length > 0;

    public bool HasOffice => OfficePath is not null || UsesAppOffice;

    public bool HasProfile => ProfilePath is not null;

    public bool HasCollection => CollectionPath is not null || UsesAppCollection;

    public string ProfileText => (SelectedProfileSource?.Value ?? AppProfileSource.FromSettingsTab) switch
    {
        AppProfileSource.FromSettingsTab when GetSettingsProfileName?.Invoke() is { Length: > 0 } name =>
            string.Format(Localizer.T("Settings tab profile: {0}"), name),
        AppProfileSource.FromSettingsTab => Localizer.T("Use profile from Settings tab"),
        AppProfileSource.CustomFile when ProfilePath is { } path => Path.GetFileName(path),
        _ => Localizer.T("None (optional)"),
    };

    public void NotifySettingsProfileChanged()
    {
        OnPropertyChanged(nameof(ProfileText));
        OnPropertyChanged(nameof(HasEffectiveProfile));
        ApplyCommand.NotifyCanExecuteChanged();
        ExportOnlineCommand.NotifyCanExecuteChanged();
    }

    private string? ResolveProfilePathForAction() => (SelectedProfileSource?.Value ?? AppProfileSource.FromSettingsTab) switch
    {
        AppProfileSource.CustomFile => ProfilePath,
        AppProfileSource.FromSettingsTab => HasSettingsProfileChanges?.Invoke() == true ? GetSettingsProfilePath?.Invoke() : null,
        _ => null,
    };

    public string CollectionText => CollectionPath is not { } path
        ? UsesAppCollection
            ? string.Format(Localizer.T("Collection open in the app · {0} packages"), AppPackageCount)
            : Localizer.T("None (optional)")
        : IsOfflinePackage(path) ? string.Format(Localizer.T("{0} · offline ZIP"), Path.GetFileName(path))
        : string.Format(Localizer.T("{0} · {1} packages"), Path.GetFileName(path), _packageCount);

    public string OfficeText => OfficePath is { } path ? Path.GetFileName(path)
        : UsesAppOffice ? string.Format(Localizer.T("Chosen on the Office page · {0} apps"), AppOfficeCount)
        : Localizer.T("None (optional)");

    /// <summary>Os programas em uma linha, para o cartão da aba Gerar mídia; o perfil é contado em Configurações.</summary>
    public string ProgramsSummary
    {
        get
        {
            var collection = CollectionPath is not { } path
                ? UsesAppCollection ? string.Format(Localizer.T("{0} packages"), AppPackageCount) : null
                : IsOfflinePackage(path) ? Localizer.T("Offline ZIP")
                : string.Format(Localizer.T("{0} packages"), _packageCount);
            var parts = string.Join(" + ", new[] { collection, HasOffice ? "Office" : null }.Where(part => part is not null));
            return parts.Length > 0 ? parts : Localizer.T("No programs chosen");
        }
    }

    public bool HasMsi => MsiPath is not null;

    public string MsiText => MsiPath is { } path ? Path.GetFileName(path) : Localizer.T("None");

    private bool IsIdle => !IsBusy;

    private bool CanRemoveOffice => !IsBusy && HasOffice;

    private bool CanRemoveMsi => !IsBusy && HasMsi;

    private bool CanRemoveProfile => !IsBusy && HasProfile;

    private bool CanRemoveCollection => !IsBusy && HasCollection;

    private bool CanUseApp => !IsBusy && CanUseAppCollection;

    private bool CanUseOffice => !IsBusy && CanUseAppOffice;

    private bool CanApply => !IsBusy && (HasCollection || HasOffice || HasEffectiveProfile);

    private bool CanExportOffline => !IsBusy && HasCollection && MsiPath is not null;

    // Um ZIP offline não volta a ser coleção online.
    private bool CanExportOnline => !IsBusy && MsiPath is not null
        && (HasCollection
            ? CollectionPath is null || !IsOfflinePackage(CollectionPath)
            : HasEffectiveProfile || HasOffice);

    internal static bool IsOfflinePackage(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task PickCollectionAsync()
    {
        if (await Pick(Localizer.T("Choose collection"), ["*.ubundle", "*.json", "*.zip"]) is { } path)
            await OpenCollectionAsync(path);
    }

    /// <summary>Aceita o arquivo só se der para ler; senão mantém a escolha anterior.</summary>
    public async Task OpenCollectionAsync(string path)
    {
        StatusMessage = "";
        if (!IsOfflinePackage(path))
        {
            if (await ReadBundleAsync(path) is not { } bundle)
                return;
            _packageCount = bundle.Entries.Count;
        }

        CollectionPath = path;
        // O mesmo caminho pode ter mudado de conteúdo.
        OnPropertyChanged(nameof(CollectionText));
    }

    [RelayCommand(CanExecute = nameof(CanRemoveCollection))]
    private void RemoveCollection()
    {
        if (CollectionPath is not null)
        {
            CollectionPath = null;
            return;
        }

        _excludeAppCollection = true;
        RefreshAppSources();
    }

    [RelayCommand(CanExecute = nameof(CanUseApp))]
    private void UseAppCollection()
    {
        _excludeAppCollection = false;
        CollectionPath = null;
        RefreshAppSources();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task PickProfileAsync()
    {
        if (await Pick(Localizer.T("Choose settings profile..."), ["*.json"]) is { } path)
            await OpenProfileAsync(path);
    }

    /// <summary>Aceita o perfil só se ele puder ir junto, com as imagens; senão mantém a escolha anterior.</summary>
    public async Task OpenProfileAsync(string path)
    {
        StatusMessage = "";
        var profile = await ProfileFolder.ReadAsync(path);
        if (profile.IsSuccess)
        {
            SelectedProfileSource = ProfileSources.First(o => o.Value == AppProfileSource.CustomFile);
            ProfilePath = profile.Value!.ProfilePath;
        }
        else
            StatusMessage = profile.Message ?? "";
    }

    [RelayCommand(CanExecute = nameof(CanRemoveProfile))]
    private void RemoveProfile()
    {
        ProfilePath = null;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task PickOfficeAsync()
    {
        if (await Pick(Localizer.T("Choose office.xml..."), ["*.xml"]) is { } path)
            OfficePath = path;
    }

    [RelayCommand(CanExecute = nameof(CanRemoveOffice))]
    private void RemoveOffice()
    {
        if (OfficePath is not null)
        {
            OfficePath = null;
            return;
        }

        _useAppOffice = false;
        RefreshAppSources();
    }

    [RelayCommand(CanExecute = nameof(CanUseOffice))]
    private void UseAppOffice()
    {
        _useAppOffice = true;
        OfficePath = null;
        RefreshAppSources();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task PickMsiAsync()
    {
        if (await Pick(Localizer.T("Select WinProvision Store MSI installer"), ["*.msi"]) is { } path)
            MsiPath = path;
    }

    [RelayCommand(CanExecute = nameof(CanRemoveMsi))]
    private void RemoveMsi() => MsiPath = null;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (Confirm is not null && !await Confirm())
            return;

        await RunAsync(async () =>
        {
            StatusMessage = Localizer.T("Applying. Follow the progress window.");
            var profilePath = ResolveProfilePathForAction();
            var workDirectory = NewWorkDirectory();
            OperationResult result;
            try
            {
                var office = TakeOffice(workDirectory);
                if (!office.IsSuccess)
                {
                    StatusMessage = office.Message ?? "";
                    return;
                }

                result = await apply(TakeCollection(workDirectory), office.Value!, profilePath, CancellationToken.None);
            }
            finally
            {
                DeleteWorkDirectory(workDirectory);
            }

            StatusMessage = result.Status == OperationStatus.NeedsReboot
                ? Localizer.T("Applied. Restart the computer to finish.")
                : result.Status == OperationStatus.PartialSuccess
                    ? Localizer.T("Applied with warnings. The reasons are in the progress window.")
                : result.IsSuccess
                    ? Localizer.T("Applied.")
                    : result.NativeExitCode is { } code
                        ? string.Format(Localizer.T("Could not apply everything (code {0})."), code)
                        : string.Format(Localizer.T("Could not apply everything: {0}"), result.Message);
        });
    }

    [RelayCommand(CanExecute = nameof(CanExportOnline))]
    private Task ExportOnlineAsync() => ExportAsync(offline: false);

    [RelayCommand(CanExecute = nameof(CanExportOffline))]
    private Task ExportOfflineAsync() => ExportAsync(offline: true);

    private async Task ExportAsync(bool offline)
    {
        if (PickFolder is null || await PickFolder() is not { } output)
            return;

        await RunAsync(async () =>
        {
            PortableProfile? profile = null;
            if (ResolveProfilePathForAction() is { } resolvedProfilePath)
            {
                var read = await ProfileFolder.ReadAsync(resolvedProfilePath);
                if (!read.IsSuccess)
                {
                    StatusMessage = read.Message ?? "";
                    return;
                }

                profile = read.Value;
            }

            var workDirectory = NewWorkDirectory();
            try
            {
                var collection = TakeCollection(workDirectory);
                var office = TakeOffice(workDirectory);
                if (!office.IsSuccess)
                {
                    StatusMessage = office.Message ?? "";
                    return;
                }

                string? online = null, zip = null;
                IReadOnlyList<OfflineSkipped> skipped = [];
                if (collection is null)
                {
                    // Sem coleção: perfil, Office ou os dois.
                }
                else if (IsOfflinePackage(collection))
                {
                    zip = collection;
                }
                else if (!offline)
                {
                    online = collection;
                }
                else
                {
                    if (await ReadBundleAsync(collection) is not { } bundle)
                        return;

                    StatusMessage = Localizer.T("Downloading the packages...");
                    Directory.CreateDirectory(workDirectory);
                    var report = await BuildOfflineAsync(bundle,
                        Path.Combine(workDirectory, ProvisioningMediaLayout.OfflineCollectionFileName));
                    skipped = report.Skipped;
                    if (report.ZipPath is null)
                    {
                        StatusMessage = Join(Localizer.T("No package could be included in the offline ZIP."), skipped);
                        return;
                    }

                    zip = report.ZipPath;
                }

                var exported = AppFolderExporter.Export(new AppFolderExportRequest(
                    output, MsiPath!, OnlineBundlePath: online, OfflineZipPath: zip, OfficeXmlPath: office.Value!.FirstOrDefault(), SecondOfficeXmlPath: office.Value!.ElementAtOrDefault(1), Skipped: skipped,
                    ProfilePath: profile?.ProfilePath, ProfileImages: profile?.Images));
                StatusMessage = exported.Value is { } value
                    ? Join(string.Format(Localizer.T("App folder exported to {0}"), value.AppDirectory), skipped)
                    : exported.Message ?? "";
            }
            finally
            {
                DeleteWorkDirectory(workDirectory);
            }
        });
    }

    private static string NewWorkDirectory() => Path.Combine(Path.GetTempPath(), $"winprovision-app-{Guid.NewGuid():N}");

    private static void DeleteWorkDirectory(string directory)
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private Task<OfflineBuildReport> BuildOfflineAsync(PackageBundle bundle, string zipPath)
    {
        var builder = new OfflinePackageBuilder(DownloadForOfflineAsync, AppContext.BaseDirectory);
        return builder.BuildAsync(OfflineRequests(bundle), zipPath, null, CancellationToken.None);
    }

    internal static List<OfflineRequest> OfflineRequests(PackageBundle bundle) => [.. bundle.Entries
        .Select(entry => new OfflineRequest(entry.ProviderId, entry.PackageId, entry.Name ?? entry.PackageId, entry.Version))];

    internal Task<OperationResult> DownloadForOfflineAsync(OfflineRequest request, string directory, CancellationToken cancellationToken) =>
        orchestrator.DownloadForOfflineAsync(new PackageIdentity(request.ProviderId, request.PackageId), directory,
            cancellationToken, new OperationDescription(request.Name) { Step = true });

    private static string Join(string message, IReadOnlyList<OfflineSkipped> skipped) =>
        skipped.Count == 0 ? message : message + " " + string.Join(" ", skipped.Select(item => $"{item.Name}: {item.Reason}"));

    internal async Task<PackageBundle?> ReadBundleAsync(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxBundleBytes)
            {
                StatusMessage = Localizer.T("The collection file exceeds 16 MB.");
                return null;
            }

            var parsed = PackageBundleCodec.Parse(await File.ReadAllBytesAsync(path));
            if (parsed.Value is null)
                StatusMessage = parsed.Message ?? Localizer.T("Could not read the collection.");
            return parsed.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = ex.Message;
            return null;
        }
    }

    private Task<string?> Pick(string title, string[] patterns) =>
        PickFile is null ? Task.FromResult<string?>(null) : PickFile(title, patterns);

    private async Task RunAsync(Func<Task> work)
    {
        IsBusy = true;
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
