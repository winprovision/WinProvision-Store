namespace WinProvision.Providers.Provisioning.Unattend;

// Modelo declarativo do arquivo de resposta. A paridade conceitual segue unattend-generator
// (Copyright (c) 2024-2026 Christoph Schneegans, MIT License).

public enum UnattendArchitecture { Amd64, X86, Arm64 }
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
public enum UnattendPowerPlan { Default, Balanced, HighPerformance, PowerSaver }
public enum UnattendDnsPreset { Default, Cloudflare, Google, Quad9, Custom }
public enum UnattendWallpaperFit { Fill, Fit, Stretch, Tile, Center, Span }
public enum UnattendScriptStage { System, DefaultUser, FirstLogon, UserOnce }
public enum UnattendScriptType { Ps1, Cmd }

// Usa 'set' em vez de 'init' nas propriedades com padrão: com 'init', o source generator de System.Text.Json
// zera os padrões de campos ausentes (especialmente em itens de listas como Accounts ou desserialização direta).

public sealed record UnattendPlan
{
    public UnattendGeneralSection General { get; set; } = new();
    public UnattendDiskSection DiskAndPe { get; set; } = new();
    public UnattendAccountsSection AccountsAndNetwork { get; set; } = new();
    public UnattendAppearanceSection Appearance { get; set; } = new();
    public UnattendSystemSection System { get; set; } = new();
    public UnattendAppsSection AppsAndScripts { get; set; } = new();
    public UnattendOutputOptions OutputOptions { get; set; } = new();
}

public sealed record UnattendGeneralSection
{
    /// <summary>Idioma de exibição (ex.: pt-BR). Vazio deixa o Setup perguntar.</summary>
    public string DisplayLanguage { get; set; } = "pt-BR";

    /// <summary>Layouts no formato <c>LCID:KLID</c> (ex.: 0416:00010416); o primeiro é o principal.</summary>
    public IReadOnlyList<string> Keyboards { get; set; } = ["0416:00010416"];

    public string TimeZone { get; set; } = "E. South America Standard Time";
    public UnattendArchitecture Architecture { get; set; } = UnattendArchitecture.Amd64;

    /// <summary>Id de <see cref="UnattendCatalogs.Editions"/>.</summary>
    public string Edition { get; set; } = "pro";

    /// <summary>Vazio gera nome aleatório.</summary>
    public string ComputerName { get; set; } = "";

    public string ProductKey { get; set; } = "";
    public bool BypassWindows11Requirements { get; set; }
    public bool BypassNetworkRequirement { get; set; }
    public bool HidePowerShellWindows { get; set; } = true;
    public bool UseDistributionShare { get; set; }
}

/// <summary>Só o que o Windows PE precisa para enxergar o disco. Quem particiona é o Setup ou a mídia WinPE própria.</summary>
public sealed record UnattendDiskSection
{
    /// <summary>Caminhos extras de drivers carregados no WinPE (ex.: Intel VMD/IRST, VirtIO).</summary>
    public IReadOnlyList<string> DriverPaths { get; set; } = [];
}

public sealed record UnattendAccount
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Password { get; set; } = "";
    public bool Administrator { get; set; } = true;

    /// <summary>A senha nunca entra em logs nem em mensagens.</summary>
    public override string ToString() => $"UnattendAccount {{ Name = {Name}, Administrator = {Administrator} }}";
}

public sealed record UnattendWifi
{
    public UnattendWifiMode Mode { get; set; } = UnattendWifiMode.Interactive;
    public string Ssid { get; set; } = "";
    public UnattendWifiAuthentication Authentication { get; set; } = UnattendWifiAuthentication.Wpa2;
    public string Password { get; set; } = "";
    public bool Hidden { get; set; }
    public bool ConnectAutomatically { get; set; } = true;
    public string ProfileXml { get; set; } = "";

    public override string ToString() => $"UnattendWifi {{ Mode = {Mode}, Ssid = {Ssid} }}";
}

public sealed record UnattendAccountsSection
{
    public UnattendAccountMode Mode { get; set; } = UnattendAccountMode.InteractiveMicrosoft;
    public IReadOnlyList<UnattendAccount> Accounts { get; set; } = [];
    public UnattendAutoLogonMode AutoLogon { get; set; } = UnattendAutoLogonMode.FirstAdministrator;
    public string BuiltinAdministratorPassword { get; set; } = "";
    public bool ObscurePasswords { get; set; } = true;
    public UnattendPasswordExpiration PasswordExpiration { get; set; } = UnattendPasswordExpiration.Never;
    public int PasswordMaxAgeDays { get; set; } = 42;
    public UnattendLockoutMode Lockout { get; set; } = UnattendLockoutMode.Default;
    public int LockoutThreshold { get; set; } = 10;
    public int LockoutDurationMinutes { get; set; } = 10;
    public int LockoutWindowMinutes { get; set; } = 10;
    public UnattendWifi Wifi { get; set; } = new();
    public bool VirtualBoxGuestAdditions { get; set; }
    public bool VmwareTools { get; set; }
    public bool VirtIoGuestTools { get; set; }
    public bool ParallelsTools { get; set; }
    public bool DisableCoreIsolation { get; set; }

    public override string ToString() => $"UnattendAccountsSection {{ Mode = {Mode}, Accounts = {Accounts.Count} }}";
}

public sealed record UnattendAppearanceSection
{
    public UnattendHiddenFiles HiddenFiles { get; set; }
    public bool ShowFileExtensions { get; set; }
    /// <summary>Mantido apenas para compatibilidade de planos antigos; ignorado em atualizações recentes do Windows 11.</summary>
    public bool ClassicContextMenu { get; set; }
    public bool LaunchToThisPc { get; set; }
    public bool ShowEndTask { get; set; }
    public UnattendSearchMode TaskbarSearch { get; set; } = UnattendSearchMode.Box;
    public UnattendPinMode TaskbarIcons { get; set; }
    public UnattendPinMode StartPins { get; set; }
    public bool DisableWidgets { get; set; }
    public bool HideTaskViewButton { get; set; }
    public bool LeftTaskbar { get; set; }
    public bool DisableBingResults { get; set; }
    public UnattendTheme Theme { get; set; }

    /// <summary>Barra e Iniciar; <c>Default</c> acompanha <see cref="Theme"/>.</summary>
    public UnattendTheme SystemTheme { get; set; }

    /// <summary><c>#RRGGBB</c>; vazio mantém a cor do Windows.</summary>
    public string AccentColor { get; set; } = "";

    public bool DisableTransparency { get; set; }
    public bool ShowClockSeconds { get; set; }
    public bool AutoHideTaskbar { get; set; }
    public UnattendWallpaper Wallpaper { get; set; } = new();
    public UnattendVisualEffects VisualEffects { get; set; }

    /// <summary>Efeitos ligados quando <see cref="VisualEffects"/> é Custom.</summary>
    public IReadOnlyList<string> CustomEffects { get; set; } = [];

    public bool CustomizeDesktopIcons { get; set; }
    public IReadOnlyList<string> DesktopIcons { get; set; } = [];
    public bool CustomizeStartFolders { get; set; }
    public IReadOnlyList<string> StartFolders { get; set; } = [];
}

/// <summary>Uma imagem é papel de parede fixo; várias viram apresentação. Nenhuma mantém o do Windows.</summary>
public sealed record UnattendWallpaper
{
    /// <summary>Caminhos relativos à pasta <c>WinProvision</c> da mídia.</summary>
    public IReadOnlyList<string> Files { get; set; } = [];

    public UnattendWallpaperFit Fit { get; set; }
    public int SlideshowMinutes { get; set; } = 30;
    public bool Shuffle { get; set; }
    public bool LockChanges { get; set; }
}

public sealed record UnattendSystemSection
{
    public UnattendExpressSettings ExpressSettings { get; set; } = UnattendExpressSettings.DisableAll;

    /// <summary>Ids de <see cref="UnattendCatalogs.Tweaks"/>.</summary>
    public IReadOnlyList<string> Tweaks { get; set; } = [];

    public UnattendLockKey NumLock { get; set; }
    public UnattendLockKey CapsLock { get; set; }
    public UnattendLockKey ScrollLock { get; set; }
    public UnattendStickyKeys StickyKeys { get; set; }

    /// <summary>Subconjunto de <see cref="UnattendCatalogs.StickyKeyFlags"/>.</summary>
    public IReadOnlyList<string> StickyKeyFlags { get; set; } = [];

    public UnattendPowerPlan PowerPlan { get; set; }
    public UnattendPowerTimeouts PowerTimeouts { get; set; } = new();
    public UnattendDns Dns { get; set; } = new();
    public bool AutomaticTime { get; set; }
    public bool AutomaticTimeZone { get; set; }
    public UnattendOemInfo Oem { get; set; } = new();
    public IReadOnlyList<UnattendEnvironmentVariable> EnvironmentVariables { get; set; } = [];
    public IReadOnlyList<UnattendFileAssociation> FileAssociations { get; set; } = [];
    public IReadOnlyList<UnattendNetworkDrive> NetworkDrives { get; set; } = [];
    public UnattendTerminal Terminal { get; set; } = new();
}

/// <summary>Windows Terminal. Vazio mantém o padrão.</summary>
public sealed record UnattendTerminal
{
    /// <summary><c>PowerShell</c>, <c>WindowsPowerShell</c>, <c>Cmd</c>, nome do perfil ou GUID.</summary>
    public string DefaultProfile { get; set; } = "";

    public string ColorScheme { get; set; } = "";
    public string FontFace { get; set; } = "";
    public int? FontSize { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => DefaultProfile.Length == 0 && ColorScheme.Length == 0 && FontFace.Length == 0 && FontSize is null;
}

/// <summary>Do sistema com <see cref="Machine"/>; senão, do usuário.</summary>
public sealed record UnattendEnvironmentVariable(string Name, string Value, bool Machine = false);

/// <summary>Associação padrão das contas novas, por exemplo <c>.txt</c> para <c>txtfile</c>.</summary>
public sealed record UnattendFileAssociation(string Extension, string ProgId, string ApplicationName = "");

/// <summary>Sem senha: o Windows pede no primeiro uso.</summary>
public sealed record UnattendNetworkDrive(string Letter, string Path, string Label = "");

/// <summary>Minutos até desligar a tela ou suspender; 0 é nunca e nulo mantém o padrão do Windows.</summary>
public sealed record UnattendPowerTimeouts
{
    public int? DisplayOnAc { get; set; }
    public int? DisplayOnBattery { get; set; }
    public int? SleepOnAc { get; set; }
    public int? SleepOnBattery { get; set; }
}

/// <summary><see cref="Primary"/> e <see cref="Secondary"/> valem somente com <c>Custom</c>.</summary>
public sealed record UnattendDns
{
    public UnattendDnsPreset Preset { get; set; }
    public string Primary { get; set; } = "";
    public string Secondary { get; set; } = "";
}

/// <summary>Dados do fabricante mostrados em "Sobre" no Windows. Vazio não grava.</summary>
public sealed record UnattendOemInfo
{
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string SupportUrl { get; set; } = "";
    public string SupportPhone { get; set; } = "";
}

public sealed record UnattendScript(UnattendScriptStage Stage, UnattendScriptType Type, string Content);

public sealed record UnattendComponent(string Name, string Pass, string Xml);

public sealed record UnattendAppsSection
{
    /// <summary>Ids de <see cref="UnattendAppCatalog.Bloatware"/>.</summary>
    public IReadOnlyList<string> RemovedApps { get; set; } = [];

    public IReadOnlyList<UnattendScript> Scripts { get; set; } = [];
    public bool RestartExplorer { get; set; }
    public string AppLockerPolicyXml { get; set; } = "";
    public IReadOnlyList<UnattendComponent> ExtraComponents { get; set; } = [];
}

public sealed record UnattendOutputOptions
{
    public bool UseNotAutounattendName { get; set; }

    public string FileName => UseNotAutounattendName ? "notautounattend.xml" : "autounattend.xml";
}
