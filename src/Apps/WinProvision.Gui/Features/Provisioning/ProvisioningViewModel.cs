using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Features.Unattend;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Leftovers;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aplica um perfil carregado; na composição é o <see cref="ProvisioningRunner.RunAsync"/>.</summary>
public delegate Task<ProvisioningReport> ProfileApply(
    LoadedProfile profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);

/// <summary>Cartão da lista de perfis.</summary>
public sealed record ProfileCard(
    ProfileEntry Entry, string Name, string Summary, bool IsDefault,
    bool IsSelected, string ActionLabel, IRelayCommand Command, IRelayCommand Rename, IRelayCommand Delete)
{
    public bool NotSelected => !IsSelected;
}

/// <summary>
/// Página Provisionamento (BLOCO-265 a 267): só apresenta e edita o perfil. Validação, leitura e aplicação
/// são do <c>Provisioning.Profile</c>.
/// </summary>
public sealed partial class ProvisioningViewModel : ExtensionPageViewModelBase
{
    private readonly ProfileApply _apply;
    private readonly IProfileGitHubClient _gitHub;
    private readonly ICloudSyncService? _sync;
    private ProvisioningLibrary _library;
    private bool _reloadPending;
    private readonly ProvisioningLog _log;
    private bool _showing;
    private string _search = "";

    public ProvisioningViewModel(ProfileApply apply, IProfileGitHubClient gitHub, string profilesDirectory,
        ProvisioningLog? log = null, ICloudSyncService? sync = null, OemWallpaperCache? wallpapers = null,
        UnattendViewModel? unattend = null)
    {
        Unattend = unattend ?? new UnattendViewModel();
        Unattend.PlanLoaded = AdoptFromPlan;
        // A ordem segue UnattendSection: geral, disco, contas, aparência, sistema e scripts.
        Unattend.ProblemOpened = tab => GoToStep(tab switch
        {
            1 => DiskStep,
            3 => PersonalizationStep,
            4 => SystemStep,
            _ => InstallStep,
        });
        Unattend.PropertyChanged += (_, e) =>
        {
            // A importação de XML e as predefinições avisam pelo modelo do arquivo de resposta.
            if (e.PropertyName == nameof(UnattendViewModel.StatusMessage))
                StatusMessage = Unattend.StatusMessage;
            if (e.PropertyName is nameof(UnattendViewModel.IsXmlValid) or "" or null)
            {
                OnPropertyChanged(nameof(Readiness));
                OnPropertyChanged(nameof(IsReady));
                OnPropertyChanged(nameof(ReadyTitle));
            }
        };
        _sync = sync;
        _wallpapers = wallpapers;
        _log = log ?? ProvisioningLog.Default;
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _gitHub = gitHub ?? throw new ArgumentNullException(nameof(gitHub));
        _library = new ProvisioningLibrary(profilesDirectory);
        Title = Localizer.T("Provisioning");
        SearchPlaceholder = Localizer.T("Search profiles, settings and packages");

        Profiles = new(_library.Entries);
        _selectedProfile = Profiles[0];
        // O nome salvo com as escolhas da instalação pode ser de outro perfil.
        ResetComputerName();
        Show();
        ShowHistory();
        BuildSteps();
    }

    /// <summary>
    /// O <c>UnattendPlan</c> da Etapa Instalação. Continua sendo o backend <c>Provisioning.Unattend</c>: a página só o
    /// hospeda e o exporta junto com o perfil.
    /// </summary>
    public UnattendViewModel Unattend { get; }

    /// <summary>Confirmação antes de alterar o sistema ou publicar: título, texto e rótulo.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Pede um texto: título, rótulo e valor inicial; <c>null</c> se cancelar.</summary>
    public Func<string, string, string, Task<string?>>? Prompt { get; set; }

    /// <summary>Seletor de arquivo para abrir, com os padrões aceitos.</summary>
    public Func<string[], Task<string?>>? PickOpen { get; set; }

    /// <summary>Seletor de arquivo para gravar, com o nome sugerido.</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    /// <summary>Seletor de pasta para exportação de mídia zero-touch.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public Func<string, Task>? CopyText { get; set; }

    public ObservableCollection<ProfileEntry> Profiles { get; }

    /// <summary>Banner da etapa Perfis: arquivos da pasta que não são perfis válidos.</summary>
    public string UnreadableWarning => _library.Unreadable > 0
        ? string.Format(Localizer.T("{0} file(s) in the profiles folder could not be read and were left untouched."), _library.Unreadable)
        : "";

    public bool HasUnreadableProfiles => _library.Unreadable > 0;

    public ObservableCollection<ProfileCard> Cards { get; } = [];

    [ObservableProperty] private ProfileEntry _selectedProfile;


    partial void OnSelectedProfileChanged(ProfileEntry value)
    {
        // O ComboBox passa por null quando a coleção muda.
        if (value is null || _showing)
            return;

        ResetComputerName();
        Show();
    }

    // ---- Resumo ----

    /// <summary>Estado da nuvem privada no selo do cabeçalho; sem a sincronização ligada o perfil é só local.</summary>
    public string SyncText => _sync?.State switch
    {
        null or CloudSyncState.Disabled => Localizer.T("Local profile"),
        CloudSyncState.Synced => Localizer.T("Synced"),
        CloudSyncState.Syncing => Localizer.T("Syncing…"),
        CloudSyncState.PendingOffline => Localizer.T("Waiting for connection"),
        CloudSyncState.Error => Localizer.T("Sync error"),
        _ => Localizer.T("Waiting to sync"),
    };

    public StatusBadgeSeverity SyncTone => _sync?.State switch
    {
        CloudSyncState.Synced => StatusBadgeSeverity.Success,
        CloudSyncState.Syncing => StatusBadgeSeverity.Info,
        CloudSyncState.Error => StatusBadgeSeverity.Error,
        CloudSyncState.PendingOffline => StatusBadgeSeverity.Warning,
        _ => StatusBadgeSeverity.Info,
    };

    public string SummaryAppearance => DescribeAppearance(SelectedProfile.Profile);

    public string SummaryPackages => string.Format(
        Localizer.T(SelectedProfile.Profile.Software.Office is null ? "{0} applications" : "{0} apps + Office"),
        SelectedProfile.Profile.Software.Packages.Count);

    /// <summary>Quantos ajustes de sistema o perfil realmente altera.</summary>
    public string SummarySystem => string.Format(Localizer.T("{0} active settings"), CountSystemSettings(SelectedProfile.Profile.System));

    internal static int CountSystemSettings(SystemSection system)
    {
        var explorer = system.Explorer;
        var count = explorer is null ? 0 : new[] { explorer.ShowFileExtensions, explorer.ShowHiddenFiles, explorer.OpenExplorerToThisPc }.Count(v => v == true);
        count += new object?[] { system.PowerPlan, system.Dns, system.LongPaths, system.PowerShellExecutionPolicy, system.Terminal,
            system.ComputerName, system.PowerTimeouts, system.Clock, system.Oem, system.TempCleanup }.Count(v => v is not null);
        return count + (system.EnvironmentVariables?.Count > 0 ? 1 : 0) + (system.FileAssociations?.Count > 0 ? 1 : 0)
            + (system.NetworkDrives?.Count > 0 ? 1 : 0);
    }

    /// <summary>O arquivo do perfil: é ele que o FirstLogon entrega ao <c>winprovision apply</c>.</summary>
    public string ProfileSourceArgument => SelectedProfile.Path;

    public string FirstLogonCommand => $"winprovision apply \"{ProfileSourceArgument}\"";

    private static string DescribeAppearance(ProvisioningProfile profile)
    {
        var parts = new List<string>();
        if (profile.Appearance.Wallpaper is { Mode: not WallpaperMode.None })
            parts.Add(Localizer.T("Wallpaper"));
        parts.Add(profile.Appearance.Theme?.AppsMode switch
        {
            ThemeMode.Dark => Localizer.T("Dark theme"),
            ThemeMode.Light => Localizer.T("Light theme"),
            _ => Localizer.T("Theme unchanged"),
        });
        return string.Join(" + ", parts);
    }

    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(SyncText));
        OnPropertyChanged(nameof(SyncTone));
        OnPropertyChanged(nameof(SummaryAppearance));
        OnPropertyChanged(nameof(SummaryPackages));
        OnPropertyChanged(nameof(SummarySystem));
        RaiseSystemSummary();
        OnPropertyChanged(nameof(Readiness));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(ReadyTitle));
        OnPropertyChanged(nameof(FirstLogonCommand));
        BuildCards();
    }

    private void BuildCards()
    {
        Cards.Clear();
        foreach (var entry in Profiles.Where(e => e.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase)))
        {
            var selected = entry == SelectedProfile;
            var target = entry;
            Cards.Add(new(entry, entry.Name, DescribeProfile(entry.Profile), entry.IsDefault, selected,
                selected ? Localizer.T("Selected") : Localizer.T("Select"),
                new RelayCommand(() => SelectedProfile = target),
                new AsyncRelayCommand(async () =>
                {
                    SelectedProfile = target;
                    await RenameAsync();
                }),
                new AsyncRelayCommand(() => DeleteAsync(target))));
        }
    }

    /// <summary>Resumo do perfil em uma linha: aplicativos, Office, tema e papel de parede.</summary>
    private static string DescribeProfile(ProvisioningProfile profile)
    {
        var parts = new List<string> { string.Format(Localizer.T("{0} applications"), profile.Software.Packages.Count) };
        if (profile.Software.Office is not null)
            parts.Add(Localizer.T("Microsoft Office"));
        parts.Add(Localizer.T(profile.Appearance.Theme?.AppsMode switch
        {
            ThemeMode.Dark => "Dark theme",
            ThemeMode.Light => "Light theme",
            _ => "Default theme",
        }));
        if (profile.Appearance.Wallpaper is { Mode: not WallpaperMode.None })
            parts.Add(Localizer.T("Wallpaper"));
        return string.Join(" · ", parts);
    }

    protected override void OnQueryChanged(string query)
    {
        _search = query;
        BuildCards();
        ShowApps();
    }

    /// <summary>Recarrega todas as abas a partir do perfil selecionado.</summary>
    private void Show()
    {
        ShowAppearance();
        ShowApps();
        ShowGeneral();
        RaiseOffice();
        ProjectToPlan();
        RefreshSummary();
    }

    partial void ShowAppearance();

    partial void ShowApps();

    partial void ShowGeneral();

    partial void ShowHistory();

    /// <summary>Grava a edição; um perfil que o backend recusaria não vai para o disco.</summary>
    private bool Persist()
    {
        var profile = SelectedProfile.Profile;
        var errors = ProvisioningProfileValidator.Validate(profile);
        if (errors.Count > 0)
        {
            StatusMessage = string.Join(" ", errors);
            return false;
        }

        profile.Metadata ??= new ProfileMetadata { Name = SelectedProfile.Name };
        if (!Try(() => _library.Save(SelectedProfile)))
            return false;

        _sync?.NotifyChanged();
        return true;
    }

    // ---- Sincronização automática ----

    public bool HasCloudSync => _sync is { State: not CloudSyncState.Disabled };

    public string CloudSyncText => _sync?.State switch
    {
        CloudSyncState.Synced => Localizer.T("Synced"),
        CloudSyncState.Syncing => Localizer.T("Syncing…"),
        CloudSyncState.PendingOffline => Localizer.T("Waiting for connection"),
        CloudSyncState.Error => Localizer.T("Sync error"),
        _ => Localizer.T("Waiting to sync"),
    };

    public void RefreshCloudSync()
    {
        OnPropertyChanged(nameof(HasCloudSync));
        OnPropertyChanged(nameof(CloudSyncText));
        OnPropertyChanged(nameof(SyncText));
        OnPropertyChanged(nameof(SyncTone));
        OnPropertyChanged(nameof(CloudSyncReady));
        OnPropertyChanged(nameof(Readiness));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(ReadyTitle));
    }

    /// <summary>Verdadeiro quando a nuvem está em dia; sem sincronização ligada não há o que esperar.</summary>
    public bool CloudSyncReady => _sync is null or { State: CloudSyncState.Synced or CloudSyncState.Disabled };

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        // Fora da thread da interface: ler e calcular hashes não trava a janela.
        if (_sync is not null)
            await Task.Run(() => _sync.SyncNowAsync());
    }

    /// <summary>Relê a pasta depois que a sincronização trouxe ou removeu perfis.</summary>
    public void ReloadLibrary()
    {
        if (IsBusy)
        {
            _reloadPending = true;
            return;
        }

        var key = SelectedProfile.Key;
        _library = new ProvisioningLibrary(_library.Directory);
        _showing = true;
        Profiles.Clear();
        foreach (var entry in _library.Entries)
            Profiles.Add(entry);
        SelectedProfile = _library.Find(key) ?? Profiles[0];
        _showing = false;
        if (!SelectedProfile.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ResetComputerName();
        OnPropertyChanged(nameof(UnreadableWarning));
        OnPropertyChanged(nameof(HasUnreadableProfiles));
        Show();
    }

    private void Edited()
    {
        Persist();
        ProjectToPlan();
        RefreshSummary();
    }

    private bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnattendException)
        {
            _log.Write($"gravação falhou em '{ex.Data[ProvisioningLibrary.PathDataKey] ?? _library.Directory}': {ex.GetType().Name}: {ex.Message}");
            StatusMessage = string.Format(Localizer.T("Could not save: {0}"), ex.Message);
            return false;
        }
    }

    // ---- Perfis ----

    private void AddAndSelect(ProfileEntry entry)
    {
        Profiles.Add(entry);
        SelectedProfile = entry;
        Persist();
        RefreshSummary();
    }

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        if (IsBusy || Prompt is null
            || await Prompt(Localizer.T("New profile"), Localizer.T("Profile name"), "") is not { } name
            || string.IsNullOrWhiteSpace(name))
            return;

        AddAndSelect(_library.Add(_library.UniqueKey(name), ProvisioningLibrary.NewProfile(name.Trim())));
    }

    private async Task RenameAsync()
    {
        if (IsBusy || Prompt is null
            || await Prompt(Localizer.T("Edit profile"), Localizer.T("Profile name"), SelectedProfile.Name) is not { } name
            || string.IsNullOrWhiteSpace(name))
            return;

        var entry = SelectedProfile;
        (entry.Profile.Metadata ??= new()).Name = name.Trim();
        Edited();
        // Força o ComboBox a reler o nome.
        var index = Profiles.IndexOf(entry);
        _showing = true;
        Profiles.RemoveAt(index);
        Profiles.Insert(index, entry);
        SelectedProfile = entry;
        _showing = false;
        RefreshSummary();
    }

    /// <summary>Envia para a Lixeira; substituível nos testes.</summary>
    public Func<string, bool> Recycle { get; set; } = WindowsLeftoverSystem.SendToRecycleBin;

    private async Task DeleteAsync(ProfileEntry entry)
    {
        if (IsBusy || Confirm is null)
            return;

        var message = string.Format(Localizer.T("The profile {0} will be deleted and its files will go to the Recycle Bin."), "\"" + entry.Name + "\"");
        if (HasCloudSync)
            message += " " + Localizer.T("It will also be removed from your private cloud and from your other PCs.");
        // A sincronização pode ter relido a pasta enquanto a pergunta estava aberta.
        if (!await Confirm(Localizer.T("Delete profile"), message, Localizer.T("Delete"))
            || IsBusy || _library.Find(entry.Key) is not { } current)
            return;

        var deleted = Try(() => _library.Delete(current, Recycle));
        ReloadLibrary();
        if (!deleted)
            return;

        _sync?.NotifyChanged();
        StatusMessage = string.Format(Localizer.T("Profile {0} deleted."), "\"" + current.Name + "\"");
    }

    [RelayCommand]
    private async Task ImportJsonAsync()
    {
        if (IsBusy || PickOpen is null || await PickOpen(["*.json"]) is not { Length: > 0 } path)
            return;

        await ImportFileAsync(path);
    }

    public async Task ImportFileAsync(string path)
    {
        var loaded = await new LocalProfileSource(path).LoadAsync();
        if (!loaded.IsSuccess || loaded.Value is null)
        {
            StatusMessage = loaded.Message ?? Localizer.T("Invalid profile.");
            return;
        }

        var profile = loaded.Value.Profile;
        var name = profile.Metadata?.Name ?? Path.GetFileNameWithoutExtension(path);
        (profile.Metadata ??= new()).Name = name;
        var entry = _library.Add(_library.UniqueKey(name), profile);

        // As imagens e o configuration.xml vêm junto, para o perfil continuar funcionando sem a origem.
        var problem = "";
        var items = profile.Appearance.Wallpaper?.Items ?? [];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].RelativePath is null)
                continue;
            var file = await loaded.Value.Assets.GetFileAsync(items[i]);
            if (!file.IsSuccess || !Try(() => items[i] = Keep(items[i], _library.ImportImage(entry, file.Value!))))
                problem = file.Message ?? StatusMessage;
        }

        if (profile.Software.Office?.ConfigurationFile is { RelativePath: not null } office)
        {
            var file = await loaded.Value.Assets.GetFileAsync(office);
            // O SHA-256 do perfil é mantido: um arquivo trocado no caminho continua sendo recusado.
            if (!file.IsSuccess || !Try(() => office.RelativePath = _library.ImportOfficeConfiguration(entry, file.Value!).RelativePath))
                problem = file.Message ?? StatusMessage;
        }

        AddAndSelect(entry);
        StatusMessage = $"{string.Format(Localizer.T("Profile {0} imported."), name)} {problem}".TrimEnd();

        static WallpaperItem Keep(WallpaperItem old, WallpaperItem copy)
        {
            copy.FileName = old.FileName;
            copy.Sha256 = old.Sha256;
            copy.RemoteRef = old.RemoteRef;
            return copy;
        }
    }

    // ---- FirstLogon ----

    [RelayCommand]
    private async Task CopyFirstLogonAsync()
    {
        // O comando aponta para o arquivo: ele precisa existir.
        if (CopyText is null || !Persist())
            return;

        await CopyText(FirstLogonCommand);
        StatusMessage = Localizer.T("Command copied.");
    }

    /// <summary>
    /// Exporta o autounattend.xml com este perfil dentro dele. O plano da tela não muda: o que vai para o arquivo é uma cópia.
    /// </summary>
    [RelayCommand]
    private async Task ExportAutounattendAsync()
    {
        if (IsBusy || !Persist())
            return;

        await ExportWithProfileAsync(Unattend.SaveAnswerFileAsync);
    }

    /// <summary>O perfil aberto e os arquivos que ele cita, para a mídia WinPE. Nulo quando não dá para ler.</summary>
    public IReadOnlyList<(string RelativePath, byte[] Content)>? ReadMediaProfileFiles()
    {
        if (!Persist())
            return null;

        var profile = SelectedProfile.Profile;
        var files = new List<(string, byte[])>
        {
            (UnattendMediaBundleBuilder.ProfileFileName, InstallationProfile(profile)),
        };
        var read = Try(() =>
        {
            foreach (var relative in RelativeFiles(profile))
                files.Add((relative, File.ReadAllBytes(Path.GetFullPath(relative, _library.Directory))));
        });
        return read ? files : null;
    }

    /// <summary>Numa instalação nova a configuração vai no arquivo de resposta: o perfil leva só programas e Office.</summary>
    private static byte[] InstallationProfile(ProvisioningProfile profile) =>
        System.Text.Encoding.UTF8.GetBytes(ProvisioningProfileSerializer.Serialize(UnattendProfileSettings.SoftwareOnly(profile)));

    private async Task ExportWithProfileAsync(Func<UnattendPlan, Task<bool>> save)
    {
        var profile = SelectedProfile.Profile;
        var files = new List<UnattendEmbeddedFile>
        {
            new(UnattendMediaBundleBuilder.ProfileFileName, InstallationProfile(profile)),
        };
        if (!Try(() =>
            {
                if (profile.Software.Office?.ConfigurationFile?.RelativePath is { } office)
                    files.Add(new(office, File.ReadAllBytes(Path.GetFullPath(office, _library.Directory))));
            }))
            return;

        var saved = await save(UnattendFirstLogonBuilder.WithProfile(UnattendProfileSettings.Apply(Unattend.Plan, profile), files));
        var notes = new List<string> { Unattend.StatusMessage };
        if (saved)
        {
            notes.Add(Localizer.T("The profile goes inside the file. For it to be applied, put WinProvision.Store-*.msi in a WinProvision folder on the installation USB drive."));
            if (profile.Appearance.Wallpaper?.Items.Any(item => item.RelativePath is not null) == true)
                notes.Add(Localizer.T("The wallpaper images are not included in this file; use the zero-touch USB drive to include them."));
        }

        StatusMessage = string.Join(" ", notes);
    }

    /// <summary>Gera o <c>unattend.iso</c> com o mesmo arquivo de resposta.</summary>
    [RelayCommand]
    private async Task GenerateIsoAsync()
    {
        if (IsBusy || !Persist())
            return;

        await ExportWithProfileAsync(Unattend.SaveIsoAsync);
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        if (PickSave is null || await PickSave(SelectedProfile.Key + ".json") is not { Length: > 0 } target || !Persist())
            return;

        var folder = Path.GetDirectoryName(target)!;
        if (Try(() =>
            {
                foreach (var relative in RelativeFiles(SelectedProfile.Profile))
                {
                    var copy = Path.GetFullPath(relative, folder);
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    var source = Path.GetFullPath(relative, _library.Directory);
                    if (!source.Equals(copy, StringComparison.OrdinalIgnoreCase))
                        File.Copy(source, copy, overwrite: true);
                }

                File.WriteAllText(target, ProvisioningProfileSerializer.Serialize(SelectedProfile.Profile));
            }))
            StatusMessage = string.Format(Localizer.T("Profile saved to {0}."), target);
    }

    /// <summary>Arquivos ao lado do perfil: imagens e o <c>configuration.xml</c> do Office.</summary>
    private static IEnumerable<string> RelativeFiles(ProvisioningProfile profile) =>
        (profile.Appearance.Wallpaper?.Items ?? []).Append<ProfileFileRef?>(profile.Software.Office?.ConfigurationFile)
            .Select(item => item?.RelativePath)
            .OfType<string>()
            .Where(ProvisioningProfileValidator.IsSafeRelativePath);

    /// <summary>Prepara uma pasta/pendrive zero-touch completo com XML, perfil, assets, manifesto SHA-256 e MSI (se disponível).</summary>
    [RelayCommand]
    private async Task ExportBundleAsync()
    {
        if (IsBusy || PickFolder is null || !Persist())
            return;
        if (!Unattend.IsXmlValid)
        {
            StatusMessage = Localizer.T("Fix the errors before saving.") + " " + string.Join(" ", Unattend.Problems.Select(problem => problem.Text));
            return;
        }

        if (await PickFolder() is not { Length: > 0 } target)
            return;

        var msiPath = await FindInstallerAsync(target);
        Try(() =>
        {
            var profile = SelectedProfile.Profile;
            var profileBytes = System.Text.Encoding.UTF8.GetBytes(ProvisioningProfileSerializer.Serialize(profile));
            var assets = new List<UnattendBundleAsset>();

            foreach (var relative in RelativeFiles(profile))
            {
                var source = Path.GetFullPath(relative, _library.Directory);
                if (File.Exists(source))
                    assets.Add(new(source, relative));
            }

            var result = UnattendMediaBundleBuilder.Export(
                new UnattendMediaBundleOptions
                {
                    Plan = Unattend.Plan,
                    TargetDirectory = target,
                    ProfileJsonBytes = profileBytes,
                    ProfileAssets = assets,
                    MsiPath = msiPath,
                });

            StatusMessage = result.Warnings.Any(warning => warning.Code == UnattendMediaBundleBuilder.MissingInstallerCode)
                ? string.Format(Localizer.T("Files saved in {0}, but the WinProvision installer is missing: copy WinProvision.Store-*.msi to {1}. Without it, the profile is not applied."),
                    result.TargetDirectory, Path.Combine(result.TargetDirectory, UnattendMediaBundleBuilder.WinProvisionFolder))
                : string.Format(Localizer.T("Zero-touch media ready in {0} ({1} files)."), result.TargetDirectory, result.Files.Count);
        });
    }

    /// <summary>O instalador que vai na mídia: ao lado do app ou, se a mídia ainda não tem um, o que a pessoa escolher.</summary>
    private async Task<string?> FindInstallerAsync(string target)
    {
        const string pattern = "WinProvision.Store-*.msi";
        if (Directory.EnumerateFiles(AppContext.BaseDirectory, pattern).FirstOrDefault() is { } bundled)
            return bundled;

        var folder = Path.Combine(target, UnattendMediaBundleBuilder.WinProvisionFolder);
        if (Directory.Exists(folder)
            && (Directory.EnumerateFiles(folder, pattern).Any() || File.Exists(Path.Combine(folder, "winprovision.exe"))))
            return null;

        if (Confirm is null || PickOpen is null
            || !await Confirm(Localizer.T("WinProvision installer"),
                Localizer.T("The media needs the WinProvision installer (.msi, version 2.0 or later) to apply the profile after Windows is installed. Choose the file now?"),
                Localizer.T("Choose file")))
            return null;

        return await PickOpen(["*.msi"]) is { Length: > 0 } path ? path : null;
    }

    // ---- Aplicação ----

    private CancellationTokenSource? _applying;

    /// <summary>Há um perfil em andamento que ainda não recebeu o pedido de cancelamento.</summary>
    [ObservableProperty]
    private bool _canCancelApply;

    [RelayCommand]
    private void CancelApply()
    {
        if (!CanCancelApply)
            return;

        CanCancelApply = false;
        StatusMessage = Localizer.T("Cancelling the profile...");
        _applying?.Cancel();
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        var entry = SelectedProfile;
        if (IsBusy || Confirm is null || !Persist()
            || !await Confirm(Localizer.T("Apply to this PC"),
                string.Format(Localizer.T("The profile {0} will be applied now and may change programs, settings and Windows. Continue?"), "\"" + entry.Name + "\""),
                Localizer.T("Apply to this PC")))
            return;

        await BusyAsync(async () =>
        {
            var loaded = await new LocalProfileSource(entry.Path, new GitHubProfileSource("", _gitHub)).LoadAsync();
            if (!loaded.IsSuccess || loaded.Value is null)
            {
                StatusMessage = loaded.Message ?? Localizer.T("Invalid profile.");
                return;
            }

            StatusMessage = Localizer.T("Running the profile...");
            var progress = new Progress<OperationProgress>(p =>
            {
                if (CanCancelApply && p.Message is { Length: > 0 } message)
                    StatusMessage = message;
            });
            using var applying = _applying = new CancellationTokenSource();
            CanCancelApply = true;
            ProvisioningReport report;
            try
            {
                report = await _apply(loaded.Value, progress, applying.Token);
            }
            catch (OperationCanceledException) when (applying.IsCancellationRequested)
            {
                StatusMessage = Localizer.T("Profile cancelled. What had already been applied stays on this PC.");
                return;
            }
            finally
            {
                CanCancelApply = false;
                _applying = null;
            }

            var failed = report.Steps.Where(step => step.Status == ProvisioningStepStatus.Failed).ToList();
            var warnings = report.Steps.Where(step => step.Warning).ToList();
            StatusMessage = failed.Count == 0 && warnings.Count > 0
                ? string.Format(Localizer.T("Profile applied with {0} warning(s): {1}"), warnings.Count, warnings[0].Message)
                : failed.Count == 0
                ? Localizer.T("Profile ran successfully.")
                : string.Format(Localizer.T("Profile applied with {0} failure(s): {1}"), failed.Count, failed[0].Message);
        });
        ShowHistory();
    }

    private async Task BusyAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException or OperationCanceledException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
            if (_reloadPending)
            {
                _reloadPending = false;
                ReloadLibrary();
            }
        }
    }
}
