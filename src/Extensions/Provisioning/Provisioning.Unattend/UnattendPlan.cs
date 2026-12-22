namespace WinProvision.Providers.Provisioning.Unattend;

// Modelo declarativo do arquivo de resposta. A paridade conceitual segue unattend-generator
// (Copyright (c) 2024-2026 Christoph Schneegans, MIT License).

public enum UnattendArchitecture { Amd64, X86, Arm64 }
public enum UnattendPeMode { Interactive, Native, GeneratedScript, CustomScript }
public enum UnattendPartitionLayout { Automatic, Gpt, Mbr }
public enum UnattendRecoveryMode { Partition, None }
public enum UnattendPagingFileMode { Automatic, Custom, None }
public enum UnattendAccountMode { InteractiveMicrosoft, InteractiveLocal, LocalAccounts }
public enum UnattendAutoLogonMode { None, FirstAdministrator, BuiltinAdministrator }
public enum UnattendPasswordExpiration { Default, Never, Days }
public enum UnattendLockoutMode { Default, Disabled, Custom }
public enum UnattendWifiMode { Interactive, Skip, Configure, ProfileXml }
public enum UnattendWifiAuthentication { Wpa2, Wpa3, Open }
public enum UnattendHiddenFiles { HideHiddenAndSystem, ShowHidden, ShowAll }
public enum UnattendSearchMode { Hide, Icon, Box, Label }
public enum UnattendPinMode { Default, RemoveAll }
public enum UnattendTheme { Default, Dark, Light }
public enum UnattendVisualEffects { Default, BestAppearance, BestPerformance, Custom }
public enum UnattendExpressSettings { DisableAll, EnableAll, Interactive }
public enum UnattendLockKey { Default, On, Off, Disabled }
public enum UnattendStickyKeys { Default, Disabled, Custom }
public enum UnattendScriptStage { System, DefaultUser, FirstLogon, UserOnce }
public enum UnattendScriptType { Ps1, Cmd }

public sealed record UnattendPlan
{
    public UnattendGeneralSection General { get; init; } = new();
    public UnattendDiskSection DiskAndPe { get; init; } = new();
    public UnattendAccountsSection AccountsAndNetwork { get; init; } = new();
    public UnattendAppearanceSection Appearance { get; init; } = new();
    public UnattendSystemSection System { get; init; } = new();
    public UnattendAppsSection AppsAndScripts { get; init; } = new();
    public UnattendOutputOptions OutputOptions { get; init; } = new();
}

public sealed record UnattendGeneralSection
{
    /// <summary>Idioma de exibição (ex.: pt-BR). Vazio deixa o Setup perguntar.</summary>
    public string DisplayLanguage { get; init; } = "pt-BR";

    /// <summary>Layouts no formato <c>LCID:KLID</c> (ex.: 0416:00010416); o primeiro é o principal.</summary>
    public IReadOnlyList<string> Keyboards { get; init; } = ["0416:00010416"];

    public string TimeZone { get; init; } = "E. South America Standard Time";
    public UnattendArchitecture Architecture { get; init; } = UnattendArchitecture.Amd64;

    /// <summary>Id de <see cref="UnattendCatalogs.Editions"/>.</summary>
    public string Edition { get; init; } = "pro";

    /// <summary>Vazio gera nome aleatório.</summary>
    public string ComputerName { get; init; } = "";

    public string ProductKey { get; init; } = "";
    public bool BypassWindows11Requirements { get; init; }
    public bool BypassNetworkRequirement { get; init; }
    public bool HidePowerShellWindows { get; init; } = true;
    public bool UseDistributionShare { get; init; }
}

public sealed record UnattendDiskSection
{
    public UnattendPeMode PeMode { get; init; } = UnattendPeMode.GeneratedScript;
    public string CustomPeScript { get; init; } = "";
    public bool CompactOs { get; init; }
    public bool Disable8Dot3Names { get; init; }
    public bool PauseBeforePartitioning { get; init; }
    public bool PauseBeforeReboot { get; init; }
    public UnattendPartitionLayout Layout { get; init; } = UnattendPartitionLayout.Gpt;
    public int DiskIndex { get; init; }

    /// <summary>
    /// No script gerado, o PE lista os discos, pede o número e a confirmação antes de apagar;
    /// <see cref="DiskIndex"/> e <see cref="RequireEmptyDisk"/> ficam sem efeito.
    /// </summary>
    public bool AskTargetDisk { get; init; }
    public int SystemPartitionMb { get; init; } = 300;
    public UnattendRecoveryMode Recovery { get; init; } = UnattendRecoveryMode.Partition;
    public int RecoveryPartitionMb { get; init; } = 1000;
    public bool RequireEmptyDisk { get; init; } = true;
    public bool OnlySataNvmeScsi { get; init; }
    public bool OnlyFixedDisk { get; init; }
    public string CustomDiskpartScript { get; init; } = "";
    public UnattendPagingFileMode PagingFile { get; init; } = UnattendPagingFileMode.Automatic;
    public int PagingInitialMb { get; init; } = 4096;
    public int PagingMaximumMb { get; init; } = 8192;

    /// <summary>Caminhos extras de drivers carregados no WinPE (ex.: Intel VMD/IRST, VirtIO).</summary>
    public IReadOnlyList<string> DriverPaths { get; init; } = [];
}

public sealed record UnattendAccount
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Password { get; init; } = "";
    public bool Administrator { get; init; } = true;

    /// <summary>A senha nunca entra em logs nem em mensagens.</summary>
    public override string ToString() => $"UnattendAccount {{ Name = {Name}, Administrator = {Administrator} }}";
}

public sealed record UnattendWifi
{
    public UnattendWifiMode Mode { get; init; } = UnattendWifiMode.Interactive;
    public string Ssid { get; init; } = "";
    public UnattendWifiAuthentication Authentication { get; init; } = UnattendWifiAuthentication.Wpa2;
    public string Password { get; init; } = "";
    public bool Hidden { get; init; }
    public bool ConnectAutomatically { get; init; } = true;
    public string ProfileXml { get; init; } = "";

    public override string ToString() => $"UnattendWifi {{ Mode = {Mode}, Ssid = {Ssid} }}";
}

public sealed record UnattendAccountsSection
{
    public UnattendAccountMode Mode { get; init; } = UnattendAccountMode.InteractiveMicrosoft;
    public IReadOnlyList<UnattendAccount> Accounts { get; init; } = [];
    public UnattendAutoLogonMode AutoLogon { get; init; } = UnattendAutoLogonMode.FirstAdministrator;
    public string BuiltinAdministratorPassword { get; init; } = "";
    public bool ObscurePasswords { get; init; } = true;
    public UnattendPasswordExpiration PasswordExpiration { get; init; } = UnattendPasswordExpiration.Never;
    public int PasswordMaxAgeDays { get; init; } = 42;
    public UnattendLockoutMode Lockout { get; init; } = UnattendLockoutMode.Default;
    public int LockoutThreshold { get; init; } = 10;
    public int LockoutDurationMinutes { get; init; } = 10;
    public int LockoutWindowMinutes { get; init; } = 10;
    public UnattendWifi Wifi { get; init; } = new();
    public bool VirtualBoxGuestAdditions { get; init; }
    public bool VmwareTools { get; init; }
    public bool VirtIoGuestTools { get; init; }
    public bool ParallelsTools { get; init; }
    public bool DisableCoreIsolation { get; init; }

    public override string ToString() => $"UnattendAccountsSection {{ Mode = {Mode}, Accounts = {Accounts.Count} }}";
}

public sealed record UnattendAppearanceSection
{
    public UnattendHiddenFiles HiddenFiles { get; init; }
    public bool ShowFileExtensions { get; init; }
    /// <summary>Mantido apenas para compatibilidade de planos antigos; ignorado em atualizações recentes do Windows 11.</summary>
    public bool ClassicContextMenu { get; init; }
    public bool LaunchToThisPc { get; init; }
    public bool ShowEndTask { get; init; }
    public UnattendSearchMode TaskbarSearch { get; init; } = UnattendSearchMode.Box;
    public UnattendPinMode TaskbarIcons { get; init; }
    public UnattendPinMode StartPins { get; init; }
    public bool DisableWidgets { get; init; }
    public bool HideTaskViewButton { get; init; }
    public bool LeftTaskbar { get; init; }
    public bool DisableBingResults { get; init; }
    public UnattendTheme Theme { get; init; }
    public UnattendVisualEffects VisualEffects { get; init; }

    /// <summary>Efeitos ligados quando <see cref="VisualEffects"/> é Custom.</summary>
    public IReadOnlyList<string> CustomEffects { get; init; } = [];

    public bool CustomizeDesktopIcons { get; init; }
    public IReadOnlyList<string> DesktopIcons { get; init; } = [];
    public bool CustomizeStartFolders { get; init; }
    public IReadOnlyList<string> StartFolders { get; init; } = [];
}

public sealed record UnattendSystemSection
{
    public UnattendExpressSettings ExpressSettings { get; init; } = UnattendExpressSettings.DisableAll;

    /// <summary>Ids de <see cref="UnattendCatalogs.Tweaks"/>.</summary>
    public IReadOnlyList<string> Tweaks { get; init; } = [];

    public UnattendLockKey NumLock { get; init; }
    public UnattendLockKey CapsLock { get; init; }
    public UnattendLockKey ScrollLock { get; init; }
    public UnattendStickyKeys StickyKeys { get; init; }

    /// <summary>Subconjunto de <see cref="UnattendCatalogs.StickyKeyFlags"/>.</summary>
    public IReadOnlyList<string> StickyKeyFlags { get; init; } = [];
}

public sealed record UnattendScript(UnattendScriptStage Stage, UnattendScriptType Type, string Content);

public sealed record UnattendComponent(string Name, string Pass, string Xml);

public sealed record UnattendAppsSection
{
    /// <summary>Ids de <see cref="UnattendAppCatalog.Bloatware"/>.</summary>
    public IReadOnlyList<string> RemovedApps { get; init; } = [];

    public IReadOnlyList<UnattendScript> Scripts { get; init; } = [];
    public bool RestartExplorer { get; init; }
    public string AppLockerPolicyXml { get; init; } = "";
    public IReadOnlyList<UnattendComponent> ExtraComponents { get; init; } = [];
}

public sealed record UnattendOutputOptions
{
    public bool UseNotAutounattendName { get; init; }

    public string FileName => UseNotAutounattendName ? "notautounattend.xml" : "autounattend.xml";
}
