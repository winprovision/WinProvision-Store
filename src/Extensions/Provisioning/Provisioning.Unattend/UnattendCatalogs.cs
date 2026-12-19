namespace WinProvision.Providers.Provisioning.Unattend;

public sealed record UnattendOption(string Id, string Name);

/// <summary>Edição do Windows e a chave genérica (só escolhe a edição, não ativa).</summary>
public sealed record UnattendEdition(string Id, string Name, string GenericKey);

public enum UnattendRemovalKind { Package, Capability, OptionalFeature, Custom }

public sealed record UnattendRemovalStep(UnattendRemovalKind Kind, string Selector);

public sealed record UnattendBloatware(string Id, string Name, bool Recommended, IReadOnlyList<UnattendRemovalStep> Steps);

public sealed record UnattendDesktopIcon(string Id, string Name, string Clsid);

public sealed record UnattendStartFolder(string Id, string Name, string Bytes);

public enum UnattendTweakCategory { Security, UpdateAndEdge, Performance }

/// <summary><see cref="Name"/> é o texto em inglês, usado também como chave de tradução.</summary>
public sealed record UnattendTweak(string Id, UnattendTweakCategory Category, string Name);

public static class UnattendCatalogs
{
    public const string InteractiveEdition = "interactive";
    public const string FirmwareEdition = "firmware";

    public static IReadOnlyList<UnattendOption> Languages { get; } =
    [
        new("", "Ask during Setup"),
        new("pt-BR", "Português (Brasil)"), new("pt-PT", "Português (Portugal)"), new("en-US", "English (United States)"),
        new("en-GB", "English (United Kingdom)"), new("es-ES", "Español (España)"), new("es-MX", "Español (México)"),
        new("fr-FR", "Français"), new("de-DE", "Deutsch"), new("it-IT", "Italiano"), new("ja-JP", "日本語"),
        new("zh-CN", "中文(简体)"), new("zh-TW", "中文(繁體)"), new("ko-KR", "한국어"), new("ru-RU", "Русский"),
        new("nl-NL", "Nederlands"), new("pl-PL", "Polski"), new("tr-TR", "Türkçe"),
    ];

    public static IReadOnlyList<UnattendOption> Keyboards { get; } =
    [
        new("0416:00010416", "Português (Brasil ABNT2)"), new("0416:00000416", "Português (Brasil ABNT)"),
        new("0816:00000816", "Português (Portugal)"), new("0409:00000409", "US"),
        new("0409:00020409", "US International"), new("0809:00000809", "United Kingdom"),
        new("040a:0000040a", "Español"), new("080a:0000080a", "Latinoamericano"),
        new("040c:0000040c", "Français (AZERTY)"), new("0407:00000407", "Deutsch"),
        new("0410:00000410", "Italiano"), new("0413:00020409", "Nederlands (US International)"),
        new("0415:00000415", "Polski"), new("041f:0000041f", "Türkçe Q"), new("0419:00000419", "Русский"),
    ];

    public static IReadOnlyList<UnattendOption> TimeZones { get; } =
    [
        new("", "Windows default"),
        new("Hawaiian Standard Time", "(UTC-10:00) Hawaii"), new("Alaskan Standard Time", "(UTC-09:00) Alaska"),
        new("Pacific Standard Time", "(UTC-08:00) Pacific Time"), new("Mountain Standard Time", "(UTC-07:00) Mountain Time"),
        new("Central Standard Time", "(UTC-06:00) Central Time"), new("Central Standard Time (Mexico)", "(UTC-06:00) Ciudad de México"),
        new("Eastern Standard Time", "(UTC-05:00) Eastern Time"), new("SA Pacific Standard Time", "(UTC-05:00) Bogotá, Lima"),
        new("SA Western Standard Time", "(UTC-04:00) Manaus, La Paz"), new("Central Brazilian Standard Time", "(UTC-04:00) Cuiabá"),
        new("E. South America Standard Time", "(UTC-03:00) Brasília"), new("Argentina Standard Time", "(UTC-03:00) Buenos Aires"),
        new("UTC", "(UTC) Coordinated Universal Time"), new("GMT Standard Time", "(UTC+00:00) London, Lisbon"),
        new("W. Europe Standard Time", "(UTC+01:00) Berlin, Rome"), new("Romance Standard Time", "(UTC+01:00) Paris, Madrid"),
        new("E. Europe Standard Time", "(UTC+02:00) Chisinau"), new("Russian Standard Time", "(UTC+03:00) Moscow"),
        new("India Standard Time", "(UTC+05:30) India"), new("China Standard Time", "(UTC+08:00) Beijing"),
        new("Tokyo Standard Time", "(UTC+09:00) Tokyo"), new("AUS Eastern Standard Time", "(UTC+10:00) Sydney"),
    ];

    // Chaves genéricas de instalação publicadas pela Microsoft (tabela WindowsEdition.json de unattend-generator, MIT).
    public static IReadOnlyList<UnattendEdition> Editions { get; } =
    [
        new(InteractiveEdition, "Ask during Setup", ""),
        new(FirmwareEdition, "Use the key stored in firmware", ""),
        new("home", "Home", "YTMG3-N6DKC-DKB77-7M9GH-8HVX7"),
        new("home_n", "Home N", "4CPRK-NM3K3-X6XXQ-RXX86-WXCHW"),
        new("home_single", "Home Single Language", "BT79Q-G7N6G-PGBYW-4YWX6-6F4BT"),
        new("pro", "Pro", "VK7JG-NPHTM-C97JM-9MPGT-3V66T"),
        new("pro_n", "Pro N", "2B87N-8KFHP-DKV6R-Y2C8J-PKCKT"),
        new("pro_education", "Pro Education", "8PTT6-RNW4C-6V7J2-C2D3X-MHBPB"),
        new("pro_education_n", "Pro Education N", "GJTYN-HDMQY-FRR76-HVGC7-QPF8P"),
        new("pro_workstations", "Pro for Workstations", "DXG7C-N36C4-C4HTG-X4T3X-2YV77"),
        new("pro_workstations_n", "Pro N for Workstations", "WYPNQ-8C467-V2W6J-TX4WX-WT2RQ"),
        new("education", "Education", "YNMGQ-8RYV3-4PGQ3-C8XTP-7CFBY"),
        new("education_n", "Education N", "84NGF-MHBT6-FXBX8-QWJK7-DRR8H"),
        new("enterprise", "Enterprise", "XGVPP-NMH47-7TTHJ-W3FW7-8HV2C"),
        new("enterprise_n", "Enterprise N", "WGGHN-J84D6-QYCPR-T7PJ7-X766F"),
    ];

    public static IReadOnlyList<UnattendTweak> Tweaks { get; } =
    [
        new("DisableAppSuggestions", UnattendTweakCategory.Performance, "Disable app suggestions (CDM)"),
        new("PreventDeviceEncryption", UnattendTweakCategory.Security, "Prevent device encryption"),
        new("AllowPowerShellScripts", UnattendTweakCategory.Security, "Allow PowerShell scripts"),
        new("EnableLongPaths", UnattendTweakCategory.Performance, "Enable long paths"),
        new("HideEdgeFirstRun", UnattendTweakCategory.UpdateAndEdge, "Hide Edge first run experience"),
        new("MakeEdgeUninstallable", UnattendTweakCategory.UpdateAndEdge, "Make Microsoft Edge uninstallable"),
        new("PreventAutomaticReboot", UnattendTweakCategory.UpdateAndEdge, "Prevent automatic Windows Update restarts"),
        new("DisableFastStartup", UnattendTweakCategory.Performance, "Disable Fast Startup"),
        new("EnableRemoteDesktop", UnattendTweakCategory.Security, "Enable Remote Desktop"),
        new("HardenSystemDriveAcl", UnattendTweakCategory.Security, "Harden system drive permissions"),
        new("DeleteJunctions", UnattendTweakCategory.Performance, "Delete legacy junction points"),
        new("DisableUac", UnattendTweakCategory.Security, "Disable User Account Control"),
        new("DisableSmartScreen", UnattendTweakCategory.Security, "Disable SmartScreen"),
        new("DisableSmartAppControl", UnattendTweakCategory.Security, "Disable Smart App Control"),
        new("DisableSystemRestore", UnattendTweakCategory.Performance, "Disable System Restore"),
        new("TurnOffSystemSounds", UnattendTweakCategory.Performance, "Turn off system sounds"),
        new("DisableLastAccess", UnattendTweakCategory.Performance, "Disable NTFS last access timestamps"),
        new("DisableEdgeStartupBoost", UnattendTweakCategory.UpdateAndEdge, "Disable Edge startup boost"),
        new("DeleteEdgeDesktopIcon", UnattendTweakCategory.UpdateAndEdge, "Delete Edge desktop icon"),
        new("PauseWindowsUpdate", UnattendTweakCategory.UpdateAndEdge, "Pause Windows Update"),
        new("DisablePointerPrecision", UnattendTweakCategory.Performance, "Disable enhanced pointer precision"),
        new("DeleteWindowsOld", UnattendTweakCategory.Performance, "Delete the Windows.old folder"),
        new("DisableRestartSignOn", UnattendTweakCategory.Security, "Disable automatic restart sign-on"),
        new("DisableWpbt", UnattendTweakCategory.Security, "Disable WPBT execution"),
        new("PreventDeviceApps", UnattendTweakCategory.Security, "Prevent automatic device app installation"),
        new("HideInfoTips", UnattendTweakCategory.Performance, "Hide File Explorer info tips"),
    ];

    public static IReadOnlyList<string> VisualEffects { get; } =
    [
        "ControlAnimations", "AnimateMinMax", "TaskbarAnimations", "DWMAeroPeekEnabled", "MenuAnimation",
        "TooltipAnimation", "SelectionFade", "DWMSaveThumbnailEnabled", "CursorShadow", "ListviewShadow",
        "ThumbnailsOrIcon", "ListviewAlphaSelect", "DragFullWindows", "ComboBoxAnimation", "FontSmoothing",
        "ListBoxSmoothScrolling", "DropShadow",
    ];

    public static IReadOnlyList<string> StickyKeyFlags { get; } =
        ["HotKeyActive", "HotKeySound", "Indicator", "AudibleFeedback", "TriState", "TwoKeysOff"];

    public static IReadOnlyList<string> ComponentPasses { get; } = ["windowsPE", "specialize", "oobeSystem"];
}
