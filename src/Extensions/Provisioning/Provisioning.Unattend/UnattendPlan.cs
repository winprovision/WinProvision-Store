using WinProvision.Contracts.Provisioning;

namespace WinProvision.Providers.Provisioning.Unattend;

// Modelo declarativo do arquivo de resposta. A paridade conceitual segue unattend-generator
// (Copyright (c) 2024-2026 Christoph Schneegans, MIT License).

public enum UnattendArchitecture { Amd64, X86, Arm64 }
public enum UnattendPagingFileMode { Automatic, Custom, None }
public enum UnattendAccountMode { InteractiveMicrosoft, InteractiveLocal, LocalAccounts }
public enum UnattendAutoLogonMode { FirstAdministrator, BuiltinAdministrator }
public enum UnattendPasswordExpiration { Default, Never, Days }
public enum UnattendLockoutMode { Default, Disabled, Custom }
public enum UnattendWifiMode { Interactive, Skip, Configure, ProfileXml }
public enum UnattendWifiAuthentication { Wpa2, Wpa3, Open }
public enum UnattendExpressSettings { DisableAll, EnableAll, Interactive }
public enum UnattendScriptStage { System, DefaultUser, FirstLogon, UserOnce }
public enum UnattendScriptType { Ps1, Cmd }

// Usa 'set' em vez de 'init' nas propriedades com padrão: com 'init', o source generator de System.Text.Json
// zera os padrões de campos ausentes (especialmente em itens de listas como Accounts ou desserialização direta).

public sealed record UnattendPlan
{
    public UnattendGeneralSection General { get; set; } = new();
    public UnattendAccountsSection AccountsAndNetwork { get; set; } = new();
    public UnattendSystemSection System { get; set; } = new();
    public UnattendScriptsSection AppsAndScripts { get; set; } = new();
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

    public override string ToString() => $"UnattendAccountsSection {{ Mode = {Mode}, Accounts = {Accounts.Count} }}";
}

public sealed record UnattendSystemSection
{
    public UnattendExpressSettings ExpressSettings { get; set; } = UnattendExpressSettings.DisableAll;
    /// <summary>Impede a criptografia automática do dispositivo (BitLocker) já na instalação.</summary>
    public bool PreventDeviceEncryption { get; set; }
    public bool Disable8Dot3Names { get; set; }
    public UnattendPagingFileMode PagingFile { get; set; } = UnattendPagingFileMode.Automatic;
    public int PagingInitialMb { get; set; } = 4096;
    public int PagingMaximumMb { get; set; } = 8192;
}

public sealed record UnattendScript(UnattendScriptStage Stage, UnattendScriptType Type, string Content);

/// <summary>Os scripts de implantação. O nome da propriedade no plano continua <c>AppsAndScripts</c>.</summary>
public sealed record UnattendScriptsSection
{
    public IReadOnlyList<UnattendScript> Scripts { get; set; } = [];
    public bool RestartExplorer { get; set; }
}

public sealed record UnattendOutputOptions
{
    public bool UseNotAutounattendName { get; set; }

    public string FileName => UseNotAutounattendName ? "notautounattend.xml" : "autounattend.xml";
}
