// Página "Arquivo de resposta" (BLOCO-258): o estado é o próprio UnattendPlan; cada propriedade lê e troca um pedaço dele.
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinProvision.Platform.Localization;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Gui.Features.Unattend;

/// <summary>Item de lista suspensa ou de botões segmentados.</summary>
public sealed record UnattendChoice(object Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Conta na lista da aba Contas.</summary>
public sealed record UnattendAccountRow(UnattendAccount Account, string Title, string Detail);

public sealed partial class UnattendViewModel : ObservableObject
{
    private readonly UnattendPlanFile? _file;
    private UnattendPlan _plan;
    private UnattendPlan _saved;

    [ObservableProperty]
    private string _statusMessage = "";

    [ObservableProperty]
    private UnattendChoice _selectedTab;

    [ObservableProperty]
    private UnattendChoice? _selectedPreset;

    /// <param name="file">Onde as escolhas ficam entre uma abertura e outra; nulo não guarda nada.</param>
    public UnattendViewModel(UnattendPlanFile? file = null)
    {
        _file = file;
        var stored = file?.Load();
        Tabs = Choices((0, "1. General"), (1, "2. Disk and PE"), (2, "3. Accounts and network"),
            (3, "4. Appearance"), (4, "5. System"), (5, "6. Apps and scripts"));
        _selectedTab = Tabs[0];
        Presets = [.. UnattendPresets.All.Select(p => new UnattendChoice(p.Id, Localizer.T(p.Name)))];
        _selectedPreset = stored is null ? Presets[0] : null;
        _saved = _plan = stored ?? UnattendPresets.All[0].Create();
        RebuildLists();
        Refresh();
    }

    public UnattendPlan Plan => _plan;

    public IReadOnlyList<UnattendChoice> Tabs { get; }
    public IReadOnlyList<UnattendChoice> Presets { get; }

    public bool IsGeneralTab => (int)SelectedTab.Value == 0;
    public bool IsDiskTab => (int)SelectedTab.Value == 1;
    public bool IsAccountsTab => (int)SelectedTab.Value == 2;
    public bool IsAppearanceTab => (int)SelectedTab.Value == 3;
    public bool IsSystemTab => (int)SelectedTab.Value == 4;
    public bool IsAppsTab => (int)SelectedTab.Value == 5;

    // A view liga os diálogos.
    public Action? GoBack { get; set; }
    public Func<Task<string?>>? PickImport { get; set; }
    public Func<string, string, Task<string?>>? PickSave { get; set; }
    public Func<Task>? ShowPreview { get; set; }
    public Func<Task>? ShowPeScript { get; set; }
    public Func<UnattendAccountEditor, Task<bool>>? EditAccountDialog { get; set; }
    public Func<Task>? ShowAccounts { get; set; }
    public Func<string, Task>? CopyText { get; set; }

    /// <summary>A tela hospedeira leva à etapa que corrige o problema clicado.</summary>
    public Action<int>? ProblemOpened { get; set; }

    [RelayCommand]
    private Task ManageAccountsAsync() => ShowAccounts?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private async Task CopyScriptAsync()
    {
        if (CopyText is null || ScriptText.Length == 0)
            return;

        await CopyText(ScriptText);
        StatusMessage = Localizer.T("Script copied.");
    }

    /// <summary>A conta que a instalação cria, em uma linha.</summary>
    public string AccountSummary
    {
        get
        {
            var section = _plan.AccountsAndNetwork;
            if (section.Mode != UnattendAccountMode.LocalAccounts || section.Accounts.Count == 0)
                return AccountMode?.Label ?? "";

            var first = section.Accounts[0];
            var parts = new List<string>
            {
                first.Name.Length > 0 ? first.Name : Localizer.T("(no name)"),
                Localizer.T(first.Administrator ? "Administrators" : "Users"),
            };
            if (section.AutoLogon != UnattendAutoLogonMode.None)
                parts.Add(Localizer.T("Automatic sign-in at first boot"));
            if (section.Accounts.Count > 1)
                parts.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localizer.T("+{0} account(s)"), section.Accounts.Count - 1));
            return string.Join(" · ", parts);
        }
    }

    public bool HasWifiDetails => IsWifiConfigure || IsWifiXml;

    partial void OnSelectedTabChanging(UnattendChoice value) => ArgumentNullException.ThrowIfNull(value);

    partial void OnSelectedTabChanged(UnattendChoice value)
    {
        foreach (var name in new[] { nameof(IsGeneralTab), nameof(IsDiskTab), nameof(IsAccountsTab), nameof(IsAppearanceTab), nameof(IsSystemTab), nameof(IsAppsTab) })
            OnPropertyChanged(name);
    }

    partial void OnSelectedPresetChanged(UnattendChoice? value)
    {
        if (value is null || UnattendPresets.Find((string)value.Value) is not { } preset)
            return;

        LoadPlan(preset.Create() with { OutputOptions = _plan.OutputOptions });
        StatusMessage = Localizer.T("Preset applied.");
    }

    /// <summary>Troca o plano inteiro (predefinição ou importação) e atualiza a tela.</summary>
    public void LoadPlan(UnattendPlan plan)
    {
        _plan = plan;
        RebuildLists();
        OnPropertyChanged(string.Empty);
        Refresh();
        PlanLoaded?.Invoke(_plan);
    }

    /// <summary>Uma predefinição ou um XML trocou o plano inteiro.</summary>
    public Action<UnattendPlan>? PlanLoaded { get; set; }

    /// <summary>A tela hospedeira projeta no plano os valores que são dela (fonte única), sem disparar <see cref="PlanLoaded"/>.</summary>
    public void Mirror(Func<UnattendPlan, UnattendPlan> change)
    {
        var next = change(_plan);
        if (next.Equals(_plan))
            return;

        _plan = next;
        RebuildTweaks();
        OnPropertyChanged(string.Empty);
        Refresh();
    }

    // ---- Infraestrutura ----

    private static List<UnattendChoice> Choices<T>(params (T Value, string Label)[] items) where T : notnull =>
        [.. items.Select(i => new UnattendChoice(i.Value, Localizer.T(i.Label)))];

    private static List<UnattendChoice> Raw(IEnumerable<UnattendOption> options) =>
        [.. options.Select(o => new UnattendChoice(o.Id, Localizer.T(o.Name)))];

    private static UnattendChoice? Find(IReadOnlyList<UnattendChoice> choices, object value) =>
        choices.FirstOrDefault(c => c.Value.Equals(value));

    private void Set(Func<UnattendPlan, UnattendPlan> change, [CallerMemberName] string property = "")
    {
        var next = change(_plan);
        if (next.Equals(_plan))
            return;

        _plan = next;
        OnPropertyChanged(property);
        Refresh();
    }

    private void General(Func<UnattendGeneralSection, UnattendGeneralSection> change, [CallerMemberName] string property = "") =>
        Set(p => p with { General = change(p.General) }, property);

    private void Disk(Func<UnattendDiskSection, UnattendDiskSection> change, [CallerMemberName] string property = "") =>
        Set(p => p with { DiskAndPe = change(p.DiskAndPe) }, property);

    private void SystemSection(Func<UnattendSystemSection, UnattendSystemSection> change, [CallerMemberName] string property = "") =>
        Set(p => p with { System = change(p.System) }, property);

    private void Account(Func<UnattendAccountsSection, UnattendAccountsSection> change, [CallerMemberName] string property = "") =>
        Set(p => p with { AccountsAndNetwork = change(p.AccountsAndNetwork) }, property);

    private void Wifi(Func<UnattendWifi, UnattendWifi> change, [CallerMemberName] string property = "") =>
        Account(a => a with { Wifi = change(a.Wifi) }, property);

    // ---- 1. Geral ----

    public IReadOnlyList<UnattendChoice> Languages { get; } = Raw(UnattendCatalogs.Languages);
    public IReadOnlyList<UnattendChoice> Keyboards { get; } = Raw(UnattendCatalogs.Keyboards);
    public IReadOnlyList<UnattendChoice> TimeZones { get; } = Raw(UnattendCatalogs.TimeZones);
    public IReadOnlyList<UnattendChoice> Architectures { get; } = Choices(
        (UnattendArchitecture.Amd64, "64-bit (x64)"), (UnattendArchitecture.X86, "32-bit"), (UnattendArchitecture.Arm64, "ARM64"));
    public IReadOnlyList<UnattendChoice> Editions { get; } =
        [.. UnattendCatalogs.Editions.Select(e => new UnattendChoice(e.Id, Localizer.T(e.Name)))];

    public UnattendChoice? Language
    {
        get => Find(Languages, _plan.General.DisplayLanguage);
        set { if (value is not null) General(g => g with { DisplayLanguage = (string)value.Value }); }
    }

    public UnattendChoice? Keyboard
    {
        get => Find(Keyboards, _plan.General.Keyboards.Count > 0 ? _plan.General.Keyboards[0] : "");
        set
        {
            var id = value?.Value as string;
            if (id is null || (_plan.General.Keyboards.Count > 0 && _plan.General.Keyboards[0] == id))
                return;
            General(g => g with { Keyboards = [id, .. g.Keyboards.Skip(1).Where(k => k != id)] });
        }
    }

    public UnattendChoice? TimeZone
    {
        get => Find(TimeZones, _plan.General.TimeZone);
        set { if (value is not null) General(g => g with { TimeZone = (string)value.Value }); }
    }

    public UnattendChoice? Architecture
    {
        get => Find(Architectures, _plan.General.Architecture);
        set { if (value is not null) General(g => g with { Architecture = (UnattendArchitecture)value.Value }); }
    }

    public UnattendChoice? Edition
    {
        get => Find(Editions, _plan.General.Edition);
        set { if (value is not null) General(g => g with { Edition = (string)value.Value }); }
    }

    public string ComputerName { get => _plan.General.ComputerName; set => General(g => g with { ComputerName = value?.Trim() ?? "" }); }
    public string ProductKey { get => _plan.General.ProductKey; set => General(g => g with { ProductKey = value?.Trim() ?? "" }); }
    public bool BypassRequirements { get => _plan.General.BypassWindows11Requirements; set => General(g => g with { BypassWindows11Requirements = value }); }
    public bool BypassNetwork { get => _plan.General.BypassNetworkRequirement; set => General(g => g with { BypassNetworkRequirement = value }); }
    public bool HidePowerShell { get => _plan.General.HidePowerShellWindows; set => General(g => g with { HidePowerShellWindows = value }); }
    public bool UseOemFolder { get => _plan.General.UseDistributionShare; set => General(g => g with { UseDistributionShare = value }); }

    // ---- 2. Disco e PE ----

    public IReadOnlyList<UnattendChoice> PeModes { get; } = Choices(
        (UnattendPeMode.Interactive, "Interactive"),
        (UnattendPeMode.Native, "Automatic (Native Setup)"),
        (UnattendPeMode.GeneratedScript, "Automatic script (.cmd)"),
        (UnattendPeMode.CustomScript, "Own .cmd script"));
    public IReadOnlyList<UnattendChoice> Layouts { get; } = Choices(
        (UnattendPartitionLayout.Automatic, "Automatic"), (UnattendPartitionLayout.Gpt, "GPT (UEFI)"), (UnattendPartitionLayout.Mbr, "MBR (BIOS)"));
    public IReadOnlyList<UnattendChoice> PagingModes { get; } = Choices(
        (UnattendPagingFileMode.Automatic, "Managed by Windows"), (UnattendPagingFileMode.Custom, "Custom size"), (UnattendPagingFileMode.None, "No paging file"));

    public UnattendChoice? PeMode
    {
        get => Find(PeModes, _plan.DiskAndPe.PeMode);
        set
        {
            if (value is null)
                return;
            Disk(d => d with { PeMode = (UnattendPeMode)value.Value });
            OnPropertyChanged(nameof(IsNativePe));
            OnPropertyChanged(nameof(IsGeneratedScript));
            OnPropertyChanged(nameof(IsCustomScript));
            OnPropertyChanged(nameof(IsInteractivePe));
            OnPropertyChanged(nameof(HasPartitionOptions));
            OnPropertyChanged(nameof(CanConfigureDrivers));
            RaisePartitionMode();
        }
    }

    public bool IsInteractivePe => _plan.DiskAndPe.PeMode == UnattendPeMode.Interactive;
    public bool IsNativePe => _plan.DiskAndPe.PeMode == UnattendPeMode.Native;
    public bool IsGeneratedScript => _plan.DiskAndPe.PeMode == UnattendPeMode.GeneratedScript;
    public bool IsCustomScript => _plan.DiskAndPe.PeMode == UnattendPeMode.CustomScript;
    public bool HasPartitionOptions => IsNativePe || IsGeneratedScript;
    public bool CanConfigureDrivers => !IsCustomScript;

    public string DriverPathsText
    {
        get => string.Join(Environment.NewLine, _plan.DiskAndPe.DriverPaths);
        set
        {
            var paths = (value ?? "")
                .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            Disk(d => d with { DriverPaths = paths });
        }
    }

    public UnattendChoice? Layout
    {
        get => Find(Layouts, _plan.DiskAndPe.Layout);
        set { if (value is not null) Disk(d => d with { Layout = (UnattendPartitionLayout)value.Value }); }
    }

    public UnattendChoice? PagingMode
    {
        get => Find(PagingModes, _plan.System.PagingFile);
        set
        {
            if (value is null)
                return;
            SystemSection(s => s with { PagingFile = (UnattendPagingFileMode)value.Value });
            OnPropertyChanged(nameof(IsCustomPaging));
        }
    }

    public bool IsCustomPaging => _plan.System.PagingFile == UnattendPagingFileMode.Custom;

    public string CustomPeScript { get => _plan.DiskAndPe.CustomPeScript; set => Disk(d => d with { CustomPeScript = value ?? "" }); }
    public string CustomDiskpartScript { get => _plan.DiskAndPe.CustomDiskpartScript; set => Disk(d => d with { CustomDiskpartScript = value ?? "" }); }
    public bool CompactOs { get => _plan.DiskAndPe.CompactOs; set => Disk(d => d with { CompactOs = value }); }
    public bool Disable8Dot3 { get => _plan.System.Disable8Dot3Names; set => SystemSection(s => s with { Disable8Dot3Names = value }); }
    public bool PauseBeforePartitioning { get => _plan.DiskAndPe.PauseBeforePartitioning; set => Disk(d => d with { PauseBeforePartitioning = value }); }
    public bool PauseBeforeReboot { get => _plan.DiskAndPe.PauseBeforeReboot; set => Disk(d => d with { PauseBeforeReboot = value }); }
    public decimal? DiskIndex { get => _plan.DiskAndPe.DiskIndex; set => Disk(d => d with { DiskIndex = (int)(value ?? 0) }); }
    public decimal? SystemPartitionMb { get => _plan.DiskAndPe.SystemPartitionMb; set => Disk(d => d with { SystemPartitionMb = (int)(value ?? 300) }); }
    public decimal? RecoveryPartitionMb { get => _plan.DiskAndPe.RecoveryPartitionMb; set => Disk(d => d with { RecoveryPartitionMb = (int)(value ?? 1000) }); }
    public decimal? PagingInitialMb { get => _plan.System.PagingInitialMb; set => SystemSection(s => s with { PagingInitialMb = (int)(value ?? 0) }); }
    public decimal? PagingMaximumMb { get => _plan.System.PagingMaximumMb; set => SystemSection(s => s with { PagingMaximumMb = (int)(value ?? 0) }); }

    public bool RecoveryPartition
    {
        get => _plan.DiskAndPe.Recovery == UnattendRecoveryMode.Partition;
        set => Disk(d => d with { Recovery = value ? UnattendRecoveryMode.Partition : UnattendRecoveryMode.None });
    }

    public bool RequireEmptyDisk { get => _plan.DiskAndPe.RequireEmptyDisk; set => Disk(d => d with { RequireEmptyDisk = value }); }
    public bool OnlySataNvmeScsi { get => _plan.DiskAndPe.OnlySataNvmeScsi; set => Disk(d => d with { OnlySataNvmeScsi = value }); }
    public bool OnlyFixedDisk { get => _plan.DiskAndPe.OnlyFixedDisk; set => Disk(d => d with { OnlyFixedDisk = value }); }

    // ---- 3. Contas e rede ----

    public ObservableCollection<UnattendAccountRow> Accounts { get; } = [];

    public IReadOnlyList<UnattendChoice> AccountModes { get; } = Choices(
        (UnattendAccountMode.LocalAccounts, "Local accounts"), (UnattendAccountMode.InteractiveLocal, "Local account during Setup"),
        (UnattendAccountMode.InteractiveMicrosoft, "Microsoft account during Setup"));
    public IReadOnlyList<UnattendChoice> AutoLogons { get; } = Choices(
        (UnattendAutoLogonMode.FirstAdministrator, "First administrator account"), (UnattendAutoLogonMode.BuiltinAdministrator, "Built-in Administrator"),
        (UnattendAutoLogonMode.None, "Do not log on automatically"));
    public IReadOnlyList<UnattendChoice> Expirations { get; } = Choices(
        (UnattendPasswordExpiration.Never, "Passwords never expire"), (UnattendPasswordExpiration.Default, "Windows default"),
        (UnattendPasswordExpiration.Days, "Expire after a number of days"));
    public IReadOnlyList<UnattendChoice> Lockouts { get; } = Choices(
        (UnattendLockoutMode.Default, "Windows default"), (UnattendLockoutMode.Disabled, "Never lock out"), (UnattendLockoutMode.Custom, "Custom"));
    public IReadOnlyList<UnattendChoice> WifiModes { get; } = Choices(
        (UnattendWifiMode.Interactive, "Interactive"), (UnattendWifiMode.Skip, "Skip"),
        (UnattendWifiMode.Configure, "Configure network"), (UnattendWifiMode.ProfileXml, "netsh XML"));
    public IReadOnlyList<UnattendChoice> WifiAuthentications { get; } = Choices(
        (UnattendWifiAuthentication.Wpa2, "WPA2"), (UnattendWifiAuthentication.Wpa3, "WPA3"), (UnattendWifiAuthentication.Open, "Open network"));

    public UnattendChoice? AccountMode
    {
        get => Find(AccountModes, _plan.AccountsAndNetwork.Mode);
        set
        {
            if (value is null)
                return;
            Account(a => a with { Mode = (UnattendAccountMode)value.Value });
            OnPropertyChanged(nameof(HasLocalAccounts));
        }
    }

    public bool HasLocalAccounts => _plan.AccountsAndNetwork.Mode == UnattendAccountMode.LocalAccounts;

    public UnattendChoice? AutoLogon
    {
        get => Find(AutoLogons, _plan.AccountsAndNetwork.AutoLogon);
        set
        {
            if (value is null)
                return;
            Account(a => a with { AutoLogon = (UnattendAutoLogonMode)value.Value });
            OnPropertyChanged(nameof(IsBuiltinAdministrator));
            RebuildAccounts();
        }
    }

    public bool IsBuiltinAdministrator => _plan.AccountsAndNetwork.AutoLogon == UnattendAutoLogonMode.BuiltinAdministrator;
    public string BuiltinPassword { get => _plan.AccountsAndNetwork.BuiltinAdministratorPassword; set => Account(a => a with { BuiltinAdministratorPassword = value ?? "" }); }
    public bool ObscurePasswords { get => _plan.AccountsAndNetwork.ObscurePasswords; set => Account(a => a with { ObscurePasswords = value }); }

    public UnattendChoice? Expiration
    {
        get => Find(Expirations, _plan.AccountsAndNetwork.PasswordExpiration);
        set
        {
            if (value is null)
                return;
            Account(a => a with { PasswordExpiration = (UnattendPasswordExpiration)value.Value });
            OnPropertyChanged(nameof(IsExpirationDays));
        }
    }

    public bool IsExpirationDays => _plan.AccountsAndNetwork.PasswordExpiration == UnattendPasswordExpiration.Days;
    public decimal? PasswordMaxAgeDays { get => _plan.AccountsAndNetwork.PasswordMaxAgeDays; set => Account(a => a with { PasswordMaxAgeDays = (int)(value ?? 42) }); }

    public UnattendChoice? Lockout
    {
        get => Find(Lockouts, _plan.AccountsAndNetwork.Lockout);
        set
        {
            if (value is null)
                return;
            Account(a => a with { Lockout = (UnattendLockoutMode)value.Value });
            OnPropertyChanged(nameof(IsCustomLockout));
        }
    }

    public bool IsCustomLockout => _plan.AccountsAndNetwork.Lockout == UnattendLockoutMode.Custom;
    public decimal? LockoutThreshold { get => _plan.AccountsAndNetwork.LockoutThreshold; set => Account(a => a with { LockoutThreshold = (int)(value ?? 10) }); }
    public decimal? LockoutDuration { get => _plan.AccountsAndNetwork.LockoutDurationMinutes; set => Account(a => a with { LockoutDurationMinutes = (int)(value ?? 10) }); }
    public decimal? LockoutWindow { get => _plan.AccountsAndNetwork.LockoutWindowMinutes; set => Account(a => a with { LockoutWindowMinutes = (int)(value ?? 10) }); }

    public UnattendChoice? WifiMode
    {
        get => Find(WifiModes, _plan.AccountsAndNetwork.Wifi.Mode);
        set
        {
            if (value is null)
                return;
            Wifi(w => w with { Mode = (UnattendWifiMode)value.Value });
            OnPropertyChanged(nameof(IsWifiConfigure));
            OnPropertyChanged(nameof(IsWifiXml));
            OnPropertyChanged(nameof(HasWifiDetails));
        }
    }

    public bool IsWifiConfigure => _plan.AccountsAndNetwork.Wifi.Mode == UnattendWifiMode.Configure;
    public bool IsWifiXml => _plan.AccountsAndNetwork.Wifi.Mode == UnattendWifiMode.ProfileXml;

    public UnattendChoice? WifiAuthentication
    {
        get => Find(WifiAuthentications, _plan.AccountsAndNetwork.Wifi.Authentication);
        set { if (value is not null) Wifi(w => w with { Authentication = (UnattendWifiAuthentication)value.Value }); }
    }

    public string WifiSsid { get => _plan.AccountsAndNetwork.Wifi.Ssid; set => Wifi(w => w with { Ssid = value ?? "" }); }
    public string WifiPassword { get => _plan.AccountsAndNetwork.Wifi.Password; set => Wifi(w => w with { Password = value ?? "" }); }
    public bool WifiHidden { get => _plan.AccountsAndNetwork.Wifi.Hidden; set => Wifi(w => w with { Hidden = value }); }
    public bool WifiAutoConnect { get => _plan.AccountsAndNetwork.Wifi.ConnectAutomatically; set => Wifi(w => w with { ConnectAutomatically = value }); }
    public string WifiProfileXml { get => _plan.AccountsAndNetwork.Wifi.ProfileXml; set => Wifi(w => w with { ProfileXml = value ?? "" }); }
    public bool VirtualBoxTools { get => _plan.AccountsAndNetwork.VirtualBoxGuestAdditions; set => Account(a => a with { VirtualBoxGuestAdditions = value }); }
    public bool VmwareTools { get => _plan.AccountsAndNetwork.VmwareTools; set => Account(a => a with { VmwareTools = value }); }
    public bool VirtIoTools { get => _plan.AccountsAndNetwork.VirtIoGuestTools; set => Account(a => a with { VirtIoGuestTools = value }); }
    public bool ParallelsTools { get => _plan.AccountsAndNetwork.ParallelsTools; set => Account(a => a with { ParallelsTools = value }); }
    public bool DisableCoreIsolation { get => _plan.AccountsAndNetwork.DisableCoreIsolation; set => Account(a => a with { DisableCoreIsolation = value }); }

    [RelayCommand]
    private Task AddAccountAsync() => EditAsync(null);

    [RelayCommand]
    private Task EditAccountAsync(UnattendAccountRow row) => EditAsync(row.Account);

    [RelayCommand]
    private void RemoveAccount(UnattendAccountRow row)
    {
        Account(a => a with { Accounts = [.. a.Accounts.Where(x => !ReferenceEquals(x, row.Account))] }, nameof(Accounts));
        RebuildAccounts();
    }

    private async Task EditAsync(UnattendAccount? current)
    {
        var editor = new UnattendAccountEditor(current);
        if (EditAccountDialog is null || !await EditAccountDialog(editor))
            return;

        SaveAccount(current, editor.ToAccount());
    }

    public void SaveAccount(UnattendAccount? current, UnattendAccount account)
    {
        Account(a => a with
        {
            Accounts = current is null ? [.. a.Accounts, account] : [.. a.Accounts.Select(x => ReferenceEquals(x, current) ? account : x)],
        }, nameof(Accounts));
        RebuildAccounts();
    }

    private void RebuildAccounts()
    {
        var section = _plan.AccountsAndNetwork;
        var logon = section.AutoLogon == UnattendAutoLogonMode.FirstAdministrator
            ? section.Accounts.FirstOrDefault(a => a.Administrator)
            : null;
        Accounts.Clear();
        foreach (var account in section.Accounts)
        {
            var group = Localizer.T(account.Administrator ? "Administrators" : "Users");
            Accounts.Add(new UnattendAccountRow(account,
                $"{(account.Name.Length > 0 ? account.Name : Localizer.T("(no name)"))}  [{group}]",
                ReferenceEquals(account, logon) ? Localizer.T("Logs on automatically at first boot") : account.DisplayName));
        }
    }

    // ---- Painel de resumo e ações ----

    public ObservableCollection<string> Summary { get; } = [];
    public ObservableCollection<UnattendProblem> Problems { get; } = [];
    public ObservableCollection<UnattendProblem> Warnings { get; } = [];
    public bool HasIssues => Problems.Count > 0 || Warnings.Count > 0;

    /// <summary>A seção "opções avançadas" está aberta.</summary>
    [ObservableProperty]
    private bool _isAdvancedOpen;

    /// <summary>Abre a aba onde o problema se corrige; os que valem para o arquivo todo não têm aba.</summary>
    [RelayCommand]
    private void OpenProblem(UnattendProblem problem)
    {
        if (problem.Tab is not { } tab)
            return;

        SelectedTab = Tabs[tab];
        IsAdvancedOpen = true;
        ProblemOpened?.Invoke(tab);
    }

    public bool IsXmlValid => Problems.Count == 0;
    public bool HasProblems => Problems.Count > 0;
    public string ValidationText => IsXmlValid
        ? Localizer.T("Valid XML")
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localizer.T("{0} error(s)"), Problems.Count);

    public bool UseNotAutounattendName
    {
        get => _plan.OutputOptions.UseNotAutounattendName;
        set
        {
            Set(p => p with { OutputOptions = p.OutputOptions with { UseNotAutounattendName = value } });
            OnPropertyChanged(nameof(DownloadLabel));
        }
    }

    public string DownloadLabel => UseNotAutounattendName
        ? Localizer.T("Download notautounattend.xml")
        : Localizer.T("Download autounattend.xml");

    private void Refresh()
    {
        if (_file is not null && !_plan.Equals(_saved))
            _file.Save(_saved = _plan);

        var validation = UnattendValidator.Validate(_plan);
        Fill(Problems, validation.Errors.Select(i => ToProblem(i, isError: true)));
        Fill(Warnings, validation.Warnings.Select(i => ToProblem(i, isError: false)));
        Fill(Summary, SummaryLines());
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(IsXmlValid));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(ValidationText));
        OnPropertyChanged(nameof(AccountSummary));
        OnPropertyChanged(nameof(BloatwareSummary));
        OnPropertyChanged(nameof(TweaksSummary));
        OnPropertyChanged(nameof(PeSummary));
        OnPropertyChanged(nameof(DiskFilterSummary));
        OnPropertyChanged(nameof(DriversPagingSummary));
        OnPropertyChanged(nameof(ShowsEmptyDiskGuard));
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> lines)
    {
        target.Clear();
        foreach (var line in lines.Distinct())
            target.Add(line);
    }

    private static string Translate(UnattendIssue issue) => issue.Arguments.Count == 0
        ? Localizer.T(issue.Template)
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localizer.T(issue.Template), [.. issue.Arguments]);

    // As abas seguem a ordem de UnattendSection; File não tem aba.
    private static UnattendProblem ToProblem(UnattendIssue issue, bool isError) =>
        new(Translate(issue), issue.Section == UnattendSection.File ? null : (int)issue.Section, isError);

    private IEnumerable<string> SummaryLines() => UnattendPlanSummary.Describe(_plan).Select(line => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        Localizer.T(line.Template),
        [.. line.Arguments.Select(a => Localizer.T(a))]));

    [RelayCommand]
    private void Back() => GoBack?.Invoke();

    [RelayCommand]
    private Task PreviewAsync() => ShowPreview?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task PreviewPeScriptAsync() => ShowPeScript?.Invoke() ?? Task.CompletedTask;

    /// <summary>Há um <c>pe.cmd</c> para mostrar.</summary>
    public bool HasPeScript => IsGeneratedScript || IsCustomScript;

    /// <summary>O <c>pe.cmd</c> legível; no XML ele aparece picado em comandos <c>echo</c>.</summary>
    public string PeScriptText() => IsXmlValid && HasPeScript
        ? System.Text.Encoding.UTF8.GetString(UnattendWinPeScriptBuilder.BuildScriptBytes(_plan))
        : string.Join(Environment.NewLine, Problems);

    /// <summary>XML da prévia, ou a lista de erros quando o plano é inválido.</summary>
    public string PreviewText() => IsXmlValid ? UnattendXmlBuilder.Build(_plan) : string.Join(Environment.NewLine, Problems);

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (PickImport is null || await PickImport() is not { } path)
            return;

        Import(path);
    }

    public void Import(string path)
    {
        try
        {
            var result = UnattendXmlImporter.ImportFile(path);
            SelectedPreset = null;
            LoadPlan(result.Plan);
            StatusMessage = result.Warnings.Count == 0
                ? Localizer.T("XML imported.")
                : string.Join(Environment.NewLine, result.Warnings.Select(Translate));
        }
        catch (Exception ex) when (ex is UnattendException or IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"{Localizer.T("Could not import the file.")} {ex.Message}";
        }
    }

    [RelayCommand]
    private Task DownloadAsync() => SaveAnswerFileAsync(_plan);

    /// <summary>Grava o XML de um plano derivado do da tela; falso quando nada foi gravado.</summary>
    public Task<bool> SaveAnswerFileAsync(UnattendPlan plan) =>
        SaveAsync(plan.OutputOptions.FileName, "xml", () => UnattendXmlBuilder.BuildBytes(plan));

    public Task<bool> SaveIsoAsync(UnattendPlan plan) => SaveAsync("unattend.iso", "iso", () => UnattendIsoWriter.Build(plan));

    [RelayCommand]
    private Task CreateIsoAsync() => SaveIsoAsync(_plan);

    private async Task<bool> SaveAsync(string name, string extension, Func<byte[]> content)
    {
        if (!IsXmlValid)
        {
            StatusMessage = Localizer.T("Fix the errors before saving.");
            return false;
        }

        if (PickSave is null || await PickSave(name, extension) is not { } path)
            return false;

        try
        {
            await File.WriteAllBytesAsync(path, content());
            StatusMessage = $"{Localizer.T("File saved:")} {path}";
            return true;
        }
        catch (Exception ex) when (ex is UnattendException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"{Localizer.T("Could not save the file.")} {ex.Message}";
            return false;
        }
    }

    partial void RebuildOtherLists();

    private void RebuildLists()
    {
        RebuildAccounts();
        RebuildOtherLists();
    }
}

/// <summary>Campos do diálogo de conta.</summary>
public sealed partial class UnattendAccountEditor : ObservableObject
{
    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private bool _isAdministrator = true;

    public UnattendAccountEditor(UnattendAccount? account)
    {
        if (account is null)
            return;

        _name = account.Name;
        _displayName = account.DisplayName;
        _password = account.Password;
        _isAdministrator = account.Administrator;
    }

    public UnattendAccount ToAccount() => new()
    {
        Name = Name?.Trim() ?? "",
        DisplayName = DisplayName?.Trim() ?? "",
        Password = Password ?? "",
        Administrator = IsAdministrator,
    };
}

/// <summary>Um erro ou aviso na tela, com a aba que o corrige.</summary>
public sealed record UnattendProblem(string Text, int? Tab, bool IsError)
{
    public string Glyph => IsError ? "✕" : "!";

    public override string ToString() => Text;
}
