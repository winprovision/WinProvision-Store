using System.Globalization;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Plano que não vira arquivo.</summary>
public sealed class UnattendException(string message) : Exception(message);

/// <summary>Parte do plano em que o problema está; <see cref="File"/> vale para o XML ou o pacote como um todo.</summary>
public enum UnattendSection { General, Disk, Accounts, Appearance, System, Apps, File }

/// <summary>
/// Um problema encontrado no plano. <see cref="Code"/> é estável; <see cref="Template"/> e <see cref="Arguments"/>
/// deixam a interface traduzir a mensagem sem interpretar o texto.
/// </summary>
public sealed record UnattendIssue(string Code, string Message)
{
    public string Template { get; init; } = Message;

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public UnattendSection Section => Code.Split('.')[0] switch
    {
        "general" => UnattendSection.General,
        "disk" => UnattendSection.Disk,
        "accounts" or "wifi" => UnattendSection.Accounts,
        "appearance" => UnattendSection.Appearance,
        "system" => UnattendSection.System,
        "apps" or "scripts" => UnattendSection.Apps,
        _ => UnattendSection.File,
    };

    /// <summary>Propriedade do <see cref="UnattendPlan"/> a corrigir, quando há uma só.</summary>
    public string? Field => Code switch
    {
        "general.language" => "General.DisplayLanguage",
        "general.keyboard" => "General.Keyboards",
        "general.timeZone" => "General.TimeZone",
        "general.edition" => "General.Edition",
        "general.computerName" => "General.ComputerName",
        "general.productKey" => "General.ProductKey",
        "general.x86" => "General.Architecture",
        "disk.driverPath" => "DiskAndPe.DriverPaths",
        "appearance.accentColor" => "Appearance.AccentColor",
        "appearance.wallpaper" => "Appearance.Wallpaper",
        "system.powerTimeouts" => "System.PowerTimeouts",
        "system.dns" => "System.Dns",
        "system.oem" => "System.Oem",
        "system.environment" => "System.EnvironmentVariables",
        "system.associations" => "System.FileAssociations",
        "system.drives" => "System.NetworkDrives",
        "system.terminal" => "System.Terminal",
        "accounts.passwordAge" => "AccountsAndNetwork.PasswordMaxAgeDays",
        "accounts.lockout" => "AccountsAndNetwork.Lockout",
        "accounts.plainText" => "AccountsAndNetwork.ObscurePasswords",
        "accounts.empty" or "accounts.name" or "accounts.computerName" or "accounts.duplicate"
            or "accounts.administrator" or "accounts.emptyPassword" or "accounts.noAdministrator" => "AccountsAndNetwork.Accounts",
        "wifi.ssid" => "AccountsAndNetwork.Wifi.Ssid",
        "wifi.password" => "AccountsAndNetwork.Wifi.Password",
        "wifi.profile" => "AccountsAndNetwork.Wifi.ProfileXml",
        "scripts.empty" => "AppsAndScripts.Scripts",
        "apps.appLocker" => "AppsAndScripts.AppLockerPolicyXml",
        "apps.component" => "AppsAndScripts.ExtraComponents",
        _ => null,
    };

    public static UnattendIssue Format(string code, string template, params string[] arguments) =>
        new(code, string.Format(CultureInfo.InvariantCulture, template, arguments)) { Template = template, Arguments = arguments };
}

public sealed record UnattendValidationResult(IReadOnlyList<UnattendIssue> Errors, IReadOnlyList<UnattendIssue> Warnings)
{
    public static UnattendValidationResult Empty { get; } = new([], []);

    public bool IsValid => Errors.Count == 0;
}
