using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Sync;
using WinProvision.Gui.Shared.Controls;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Profile;

namespace WinProvision.Gui.Features.Provisioning;

/// <summary>Aplica um perfil carregado; na composição é o <see cref="ProvisioningRunner.RunAsync"/>.</summary>
public delegate Task<ProvisioningReport> ProfileApply(
    LoadedProfile profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);

/// <summary>Cartão da lista de perfis.</summary>
public sealed record ProfileCard(
    ProfileEntry Entry, string Name, string Detail, string Badge, StatusBadgeSeverity Tone,
    bool IsSelected, string ActionLabel, IRelayCommand Command)
{
    public bool HasBadge => Badge.Length > 0;
}

/// <summary>
/// Página Provisionamento (BLOCO-265 a 267): só apresenta e edita o perfil. Validação, leitura, Gist e aplicação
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
        ProvisioningLog? log = null, ICloudSyncService? sync = null, OemWallpaperCache? wallpapers = null)
    {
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
        if (_library.Unreadable > 0)
            StatusMessage = string.Format(Localizer.T("{0} file(s) in the profiles folder could not be read and were left untouched."), _library.Unreadable);
        Show();
        ShowHistory();
    }

    /// <summary>Confirmação antes de alterar o sistema ou publicar: título, texto e rótulo.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Pede um texto: título, rótulo e valor inicial; <c>null</c> se cancelar.</summary>
    public Func<string, string, string, Task<string?>>? Prompt { get; set; }

    /// <summary>Seletor de arquivo para abrir, com os padrões aceitos.</summary>
    public Func<string[], Task<string?>>? PickOpen { get; set; }

    /// <summary>Seletor de arquivo para gravar, com o nome sugerido.</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    public Func<string, Task>? CopyText { get; set; }

    /// <summary>Leva a fonte do perfil ao FirstLogon do autounattend.xml.</summary>
    public Action<string>? SendToUnattend { get; set; }

    public ObservableCollection<ProfileEntry> Profiles { get; }

    public ObservableCollection<ProfileCard> Cards { get; } = [];

    [ObservableProperty] private ProfileEntry _selectedProfile;

    [ObservableProperty] private int _tabIndex;

    [ObservableProperty] private string _gistUrl = "";

    public bool IsProfilesTab => TabIndex == 0;

    public bool IsAppearanceTab => TabIndex == 1;

    public bool IsGeneralTab => TabIndex == 2;

    public bool IsAppsTab => TabIndex == 3;

    public bool IsHistoryTab => TabIndex == 4;

    partial void OnTabIndexChanged(int value)
    {
        // Outra execução (CLI, FirstLogon) pode ter acontecido desde a última leitura.
        if (value == 4)
            ShowHistory();

        OnPropertyChanged(nameof(IsProfilesTab));
        OnPropertyChanged(nameof(IsAppearanceTab));
        OnPropertyChanged(nameof(IsGeneralTab));
        OnPropertyChanged(nameof(IsAppsTab));
        OnPropertyChanged(nameof(IsHistoryTab));

        // As miniaturas só são baixadas quando a aba Aparência é aberta.
        if (value == 1)
            _ = LoadWallpaperGalleryAsync();
    }

    partial void OnSelectedProfileChanged(ProfileEntry value)
    {
        // O ComboBox passa por null quando a coleção muda.
        if (value is not null && !_showing)
            Show();
    }

    // ---- Resumo ----

    public string SyncText => SelectedProfile.Sync switch
    {
        ProfileSyncState.Synced => Localizer.T("Gist synced"),
        ProfileSyncState.Pending => Localizer.T("Gist pending"),
        _ => Localizer.T("Local profile"),
    };

    public StatusBadgeSeverity SyncTone => SelectedProfile.Sync switch
    {
        ProfileSyncState.Synced => StatusBadgeSeverity.Success,
        ProfileSyncState.Pending => StatusBadgeSeverity.Warning,
        _ => StatusBadgeSeverity.Info,
    };

    public bool IsSynced => SelectedProfile.Sync == ProfileSyncState.Synced;

    public string SummaryAppearance => DescribeAppearance(SelectedProfile.Profile);

    public string SummaryPackages => string.Format(Localizer.T("{0} packages selected"), SelectedProfile.Profile.Software.Packages.Count);

    public string GistButtonLabel => SelectedProfile.Link.GistId is null ? Localizer.T("Create Gist") : Localizer.T("Update Gist");

    /// <summary>Gist quando publicado e em dia com ele; senão o arquivo local.</summary>
    public string ProfileSourceArgument => SelectedProfile.Link.GistId is { } id ? $"gist:{id}" : SelectedProfile.Path;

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
        OnPropertyChanged(nameof(IsSynced));
        OnPropertyChanged(nameof(SummaryAppearance));
        OnPropertyChanged(nameof(SummaryPackages));
        OnPropertyChanged(nameof(GistButtonLabel));
        OnPropertyChanged(nameof(FirstLogonCommand));
        BuildCards();
    }

    private void BuildCards()
    {
        Cards.Clear();
        foreach (var entry in Profiles.Where(e => e.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase)))
        {
            var selected = entry == SelectedProfile;
            var (badge, tone) = entry.Sync == ProfileSyncState.Pending ? (Localizer.T("Pending"), StatusBadgeSeverity.Warning)
                : entry.IsDefault ? (Localizer.T("Default"), StatusBadgeSeverity.Info)
                : ("", StatusBadgeSeverity.Info);
            var detail = $"{DescribeAppearance(entry.Profile)} • "
                + string.Format(Localizer.T("{0} packages"), entry.Profile.Software.Packages.Count);
            Cards.Add(new(entry, entry.Name, detail, badge, tone, selected,
                selected ? Localizer.T("Edit") : Localizer.T("Select"),
                selected ? new AsyncRelayCommand(RenameAsync) : new RelayCommand(() => SelectedProfile = entry)));
        }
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
        GistUrl = SelectedProfile.Link.GistId is { } id ? $"https://gist.github.com/{id}" : "";
        ShowAppearance();
        ShowApps();
        ShowGeneral();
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
    }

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
        Show();
    }

    private void Edited()
    {
        Persist();
        RefreshSummary();
    }

    private bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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

        // As imagens vêm junto, para o perfil continuar funcionando sem a origem.
        var items = profile.Appearance.Wallpaper?.Items ?? [];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].RelativePath is null)
                continue;
            var file = await loaded.Value.Assets.GetFileAsync(items[i]);
            if (!file.IsSuccess || !Try(() => items[i] = Keep(items[i], _library.ImportImage(entry, file.Value!))))
                StatusMessage = file.Message ?? StatusMessage;
        }

        AddAndSelect(entry);
        StatusMessage = string.Format(Localizer.T("Profile {0} imported."), name);

        static WallpaperItem Keep(WallpaperItem old, WallpaperItem copy)
        {
            copy.FileName = old.FileName;
            copy.Sha256 = old.Sha256;
            copy.RemoteRef = old.RemoteRef;
            return copy;
        }
    }

    // ---- Gist e FirstLogon ----

    [RelayCommand]
    private async Task LinkGistAsync()
    {
        if (IsBusy || Prompt is null
            || await Prompt(Localizer.T("Link Gist"), Localizer.T("Gist URL (JSON)"), "") is not { } url
            || string.IsNullOrWhiteSpace(url))
            return;

        await LinkGistAsync(url.Trim());
    }

    /// <summary>Baixa o <c>profile.json</c> do Gist para um novo perfil vinculado.</summary>
    public async Task LinkGistAsync(string url)
    {
        if (!GitHubProfileSource.TryParseGist(url, out var id))
        {
            StatusMessage = Localizer.T("Enter a https://gist.github.com/... address.");
            return;
        }

        await BusyAsync(async () =>
        {
            var loaded = await new GitHubProfileSource(id, _gitHub).LoadAsync();
            if (!loaded.IsSuccess || loaded.Value is null)
            {
                StatusMessage = loaded.Message ?? Localizer.T("Invalid profile.");
                return;
            }

            var profile = loaded.Value.Profile;
            var name = profile.Metadata?.Name ?? $"Gist {id[..Math.Min(8, id.Length)]}";
            (profile.Metadata ??= new()).Name = name;
            var entry = _library.Add(_library.UniqueKey(name), profile);
            entry.Link.GistId = id;
            entry.Link.SyncedSha256 = ProvisioningLibrary.Hash(profile);
            AddAndSelect(entry);
            StatusMessage = string.Format(Localizer.T("Profile {0} imported."), name);
        });
    }

    [RelayCommand]
    private async Task UpdateGistAsync()
    {
        if (IsBusy)
            return;

        var entry = SelectedProfile;
        if ((entry.Profile.Appearance.Wallpaper?.Items ?? []).Any(item => item.RemoteRef is null))
        {
            StatusMessage = Localizer.T("A Gist profile can only use remote images (owner/repo/path). Replace the local images before publishing.");
            return;
        }

        if (Confirm is null || !await Confirm(GistButtonLabel,
                string.Format(Localizer.T("The profile {0} will be sent to a secret Gist in your GitHub account. Anyone with its link can read it."), "\"" + entry.Name + "\""),
                GistButtonLabel))
            return;

        await BusyAsync(async () =>
        {
            if (!Persist())
                return;

            var saved = await _gitHub.SaveGistFileAsync(entry.Link.GistId, LocalProfileSource.FileName,
                ProvisioningProfileSerializer.Serialize(entry.Profile));
            if (!saved.IsSuccess)
            {
                StatusMessage = saved.Message ?? Localizer.T("Failed to update the Gist.");
                return;
            }

            entry.Link.GistId = saved.Value;
            entry.Link.SyncedSha256 = ProvisioningLibrary.Hash(entry.Profile);
            Try(_library.SaveLinks);
            GistUrl = $"https://gist.github.com/{saved.Value}";
            RefreshSummary();
            StatusMessage = Localizer.T("Gist updated.");
        });
    }

    [RelayCommand]
    private async Task CopyFirstLogonAsync()
    {
        // O comando aponta para o arquivo: ele precisa existir.
        if (CopyText is null || !Persist())
            return;

        await CopyText(FirstLogonCommand);
        StatusMessage = Localizer.T("Command copied.");
    }

    [RelayCommand]
    private void SendFirstLogon()
    {
        if (Persist())
            SendToUnattend?.Invoke(ProfileSourceArgument);
    }

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        if (PickSave is null || await PickSave(SelectedProfile.Key + ".json") is not { Length: > 0 } target || !Persist())
            return;

        var folder = Path.GetDirectoryName(target)!;
        if (Try(() =>
            {
                foreach (var item in SelectedProfile.Profile.Appearance.Wallpaper?.Items ?? [])
                {
                    if (item.RelativePath is not { } relative || !ProvisioningProfileValidator.IsSafeRelativePath(relative))
                        continue;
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

    // ---- Aplicação ----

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
                if (IsBusy && p.Message is { Length: > 0 } message)
                    StatusMessage = message;
            });
            var report = await _apply(loaded.Value, progress, CancellationToken.None);
            var failed = report.Steps.Where(step => step.Status == ProvisioningStepStatus.Failed).ToList();
            StatusMessage = failed.Count == 0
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
