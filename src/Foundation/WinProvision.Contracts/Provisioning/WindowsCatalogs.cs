// Catálogos de ajustes do Windows e de aplicativos pré-instalados, usados pelo perfil e pelo arquivo de resposta.
// Tabelas adaptadas de unattend-generator (resource/Bloatware.json). Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
namespace WinProvision.Contracts.Provisioning;

public enum WindowsAppRemovalKind { Package, Capability, OptionalFeature, Custom }

public sealed record WindowsAppRemovalStep(WindowsAppRemovalKind Kind, string Selector);

public sealed record WindowsApp(string Id, string Name, bool Recommended, IReadOnlyList<WindowsAppRemovalStep> Steps);

public enum WindowsTweakCategory { Security, UpdateAndEdge, Performance }

/// <summary><see cref="Name"/> é o texto em inglês, usado também como chave de tradução.</summary>
public sealed record WindowsTweak(string Id, WindowsTweakCategory Category, string Name);

public static class WindowsCatalogs
{
    public static IReadOnlyList<WindowsTweak> Tweaks { get; } =
    [
        new("DisableAppSuggestions", WindowsTweakCategory.Performance, "Disable app suggestions (CDM)"),
        new("PreventDeviceEncryption", WindowsTweakCategory.Security, "Prevent device encryption"),
        new("AllowPowerShellScripts", WindowsTweakCategory.Security, "Allow PowerShell scripts"),
        new("EnableLongPaths", WindowsTweakCategory.Performance, "Enable long paths"),
        new("HideEdgeFirstRun", WindowsTweakCategory.UpdateAndEdge, "Hide Edge first run experience"),
        new("MakeEdgeUninstallable", WindowsTweakCategory.UpdateAndEdge, "Make Microsoft Edge uninstallable"),
        new("PreventAutomaticReboot", WindowsTweakCategory.UpdateAndEdge, "Prevent automatic Windows Update restarts"),
        new("DisableFastStartup", WindowsTweakCategory.Performance, "Disable Fast Startup"),
        new("EnableRemoteDesktop", WindowsTweakCategory.Security, "Enable Remote Desktop"),
        new("HardenSystemDriveAcl", WindowsTweakCategory.Security, "Harden system drive permissions"),
        new("DeleteJunctions", WindowsTweakCategory.Performance, "Delete legacy junction points"),
        new("DisableUac", WindowsTweakCategory.Security, "Disable User Account Control"),
        new("DisableSmartScreen", WindowsTweakCategory.Security, "Disable SmartScreen"),
        new("DisableSmartAppControl", WindowsTweakCategory.Security, "Disable Smart App Control"),
        new("DisableSystemRestore", WindowsTweakCategory.Performance, "Disable System Restore"),
        new("TurnOffSystemSounds", WindowsTweakCategory.Performance, "Turn off system sounds"),
        new("DisableLastAccess", WindowsTweakCategory.Performance, "Disable NTFS last access timestamps"),
        new("DisableEdgeStartupBoost", WindowsTweakCategory.UpdateAndEdge, "Disable Edge startup boost"),
        new("DeleteEdgeDesktopIcon", WindowsTweakCategory.UpdateAndEdge, "Delete Edge desktop icon"),
        new("PauseWindowsUpdate", WindowsTweakCategory.UpdateAndEdge, "Pause Windows Update"),
        new("DisablePointerPrecision", WindowsTweakCategory.Performance, "Disable enhanced pointer precision"),
        new("DeleteWindowsOld", WindowsTweakCategory.Performance, "Delete the Windows.old folder"),
        new("DisableRestartSignOn", WindowsTweakCategory.Security, "Disable automatic restart sign-on"),
        new("DisableWpbt", WindowsTweakCategory.Security, "Disable WPBT execution"),
        new("PreventDeviceApps", WindowsTweakCategory.Security, "Prevent automatic device app installation"),
        new("HideInfoTips", WindowsTweakCategory.Performance, "Hide File Explorer info tips"),
    ];

    public static IReadOnlyList<WindowsApp> Apps { get; } =
    [
        new("InternetExplorer", "Internet Explorer", false, [new(WindowsAppRemovalKind.Capability, "Browser.InternetExplorer"), new(WindowsAppRemovalKind.Custom, "")]),
        new("WindowsMediaPlayer", "Windows Media Player (classic)", false, [new(WindowsAppRemovalKind.Capability, "Media.WindowsMediaPlayer")]),
        new("ZuneMusic", "Windows Media Player (modern)", false, [new(WindowsAppRemovalKind.Package, "Microsoft.ZuneMusic")]),
        new("MediaFeatures", "Media Features", false, [new(WindowsAppRemovalKind.OptionalFeature, "MediaPlayback")]),
        new("WordPad", "WordPad", false, [new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.WordPad")]),
        new("NotepadClassic", "Notepad (classic)", false, [new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.Notepad"), new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.Notepad.System")]),
        new("Notepad", "Notepad (modern)", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsNotepad"), new(WindowsAppRemovalKind.Custom, "")]),
        new("StepsRecorder", "Steps Recorder", false, [new(WindowsAppRemovalKind.Capability, "App.StepsRecorder")]),
        new("Paint", "Paint", false, [new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.MSPaint"), new(WindowsAppRemovalKind.Package, "Microsoft.Paint")]),
        new("Paint3D", "Paint 3D", false, [new(WindowsAppRemovalKind.Package, "Microsoft.MSPaint")]),
        new("Skype", "Skype", false, [new(WindowsAppRemovalKind.Package, "Microsoft.SkypeApp")]),
        new("SnippingTool", "Snipping Tool", false, [new(WindowsAppRemovalKind.Package, "Microsoft.ScreenSketch"), new(WindowsAppRemovalKind.OptionalFeature, "Microsoft-SnippingTool"), new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.SnippingTool")]),
        new("ZuneVideo", "Movies & TV", false, [new(WindowsAppRemovalKind.Package, "Microsoft.ZuneVideo")]),
        new("XboxApps", "Xbox Apps", true, [new(WindowsAppRemovalKind.Package, "Microsoft.Xbox.TCUI"), new(WindowsAppRemovalKind.Package, "Microsoft.XboxApp"), new(WindowsAppRemovalKind.Package, "Microsoft.XboxGameOverlay"), new(WindowsAppRemovalKind.Package, "Microsoft.XboxGamingOverlay"), new(WindowsAppRemovalKind.Package, "Microsoft.XboxIdentityProvider"), new(WindowsAppRemovalKind.Package, "Microsoft.XboxSpeechToTextOverlay"), new(WindowsAppRemovalKind.Package, "Microsoft.GamingApp"), new(WindowsAppRemovalKind.Custom, "")]),
        new("Photos", "Photos", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Windows.Photos")]),
        new("News", "News", true, [new(WindowsAppRemovalKind.Package, "Microsoft.BingNews")]),
        new("Weather", "Weather", true, [new(WindowsAppRemovalKind.Package, "Microsoft.BingWeather")]),
        new("People", "People", false, [new(WindowsAppRemovalKind.Package, "Microsoft.People")]),
        new("ToDo", "To Do", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Todos")]),
        new("Solitaire", "Solitaire Collection", true, [new(WindowsAppRemovalKind.Package, "Microsoft.MicrosoftSolitaireCollection")]),
        new("StickyNotes", "Sticky Notes", false, [new(WindowsAppRemovalKind.Package, "Microsoft.MicrosoftStickyNotes")]),
        new("3DViewer", "3D Viewer", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Microsoft3DViewer")]),
        new("Maps", "Maps", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsMaps")]),
        new("VoiceRecorder", "Voice Recorder", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsSoundRecorder")]),
        new("Clipchamp", "Clipchamp", true, [new(WindowsAppRemovalKind.Package, "Clipchamp.Clipchamp")]),
        new("PowerAutomate", "Power Automate", false, [new(WindowsAppRemovalKind.Package, "Microsoft.PowerAutomateDesktop")]),
        new("WindowsTerminal", "Windows Terminal", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsTerminal")]),
        new("OneNote", "OneNote", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Office.OneNote")]),
        new("Clock", "Clock", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsAlarms")]),
        new("Calculator", "Calculator", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsCalculator")]),
        new("Camera", "Camera", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsCamera")]),
        new("YourPhone", "Your Phone / Phone Link", false, [new(WindowsAppRemovalKind.Package, "Microsoft.YourPhone")]),
        new("GetHelp", "Get Help", true, [new(WindowsAppRemovalKind.Package, "Microsoft.GetHelp")]),
        new("FeedbackHub", "Feedback Hub", true, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsFeedbackHub")]),
        new("Office365", "Office 365", true, [new(WindowsAppRemovalKind.Package, "Microsoft.MicrosoftOfficeHub")]),
        new("GetStarted", "Tips", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Getstarted")]),
        new("Cortana", "Cortana", true, [new(WindowsAppRemovalKind.Package, "Microsoft.549981C3F5F10")]),
        new("MathInputPanel", "Math Input Panel", false, [new(WindowsAppRemovalKind.Capability, "MathRecognizer")]),
        new("PowerShellISE", "PowerShell ISE", false, [new(WindowsAppRemovalKind.Capability, "Microsoft.Windows.PowerShell.ISE")]),
        new("OpenSSHClient", "OpenSSH Client", false, [new(WindowsAppRemovalKind.Capability, "OpenSSH.Client")]),
        new("OneDrive", "OneDrive", false, [new(WindowsAppRemovalKind.Custom, "")]),
        new("Teams", "Teams", true, [new(WindowsAppRemovalKind.Custom, ""), new(WindowsAppRemovalKind.Package, "MicrosoftTeams"), new(WindowsAppRemovalKind.Package, "MSTeams")]),
        new("QuickAssist", "Quick Assist", false, [new(WindowsAppRemovalKind.Capability, "App.Support.QuickAssist"), new(WindowsAppRemovalKind.Package, "MicrosoftCorporationII.QuickAssist")]),
        new("Family", "Family", false, [new(WindowsAppRemovalKind.Package, "MicrosoftCorporationII.MicrosoftFamily")]),
        new("MailCalendar", "Mail and Calendar", false, [new(WindowsAppRemovalKind.Package, "microsoft.windowscommunicationsapps")]),
        new("Outlook", "Outlook for Windows", false, [new(WindowsAppRemovalKind.Custom, ""), new(WindowsAppRemovalKind.Package, "Microsoft.OutlookForWindows")]),
        new("DevHome", "Dev Home", false, [new(WindowsAppRemovalKind.Custom, ""), new(WindowsAppRemovalKind.Package, "Microsoft.Windows.DevHome")]),
        new("Copilot", "Copilot", true, [new(WindowsAppRemovalKind.Package, "Microsoft.Copilot"), new(WindowsAppRemovalKind.Custom, "")]),
        new("BingSearch", "Bing Search", true, [new(WindowsAppRemovalKind.Package, "Microsoft.BingSearch")]),
        new("MixedReality", "Mixed Reality", true, [new(WindowsAppRemovalKind.Package, "Microsoft.MixedReality.Portal")]),
        new("Recall", "Recall", true, [new(WindowsAppRemovalKind.OptionalFeature, "Recall")]),
        new("RdpClient", "Remote Desktop Client", false, [new(WindowsAppRemovalKind.OptionalFeature, "Microsoft-RemoteDesktopConnection")]),
        new("Wallet", "Wallet", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Wallet")]),
        new("WindowsHello", "Facial recognition (Windows Hello)", false, [new(WindowsAppRemovalKind.Capability, "Hello.Face.18967"), new(WindowsAppRemovalKind.Capability, "Hello.Face.Migration.18967"), new(WindowsAppRemovalKind.Capability, "Hello.Face.20134")]),
        new("PowerShell2", "PowerShell 2.0", false, [new(WindowsAppRemovalKind.OptionalFeature, "MicrosoftWindowsPowerShellV2Root")]),
        new("Handwriting", "Handwriting (all languages)", false, [new(WindowsAppRemovalKind.Capability, "Language.Handwriting")]),
        new("Speech", "Speech (all languages)", false, [new(WindowsAppRemovalKind.Capability, "Language.Speech"), new(WindowsAppRemovalKind.Capability, "Language.TextToSpeech")]),
        new("OneSync", "OneSync", false, [new(WindowsAppRemovalKind.Capability, "OneCoreUAP.OneSync")]),
        new("GameAssist", "Game Assist", false, [new(WindowsAppRemovalKind.Package, "Microsoft.Edge.GameAssist")]),
        new("Store", "Microsoft Store", false, [new(WindowsAppRemovalKind.Package, "Microsoft.WindowsStore"), new(WindowsAppRemovalKind.Package, "Microsoft.StorePurchaseApp")]),
    ];
}
