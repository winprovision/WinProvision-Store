using System.Xml.Linq;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Provisioning.Unattend.Tests;

internal static class TestPlans
{
    public static readonly XNamespace U = UnattendXmlBuilder.Ns;

    public static UnattendPlan Preset(string id) => UnattendPresets.Find(id)!.Create();

    /// <summary>Plano que liga praticamente todas as opções, para exercitar cada ramo do gerador.</summary>
    public static UnattendPlan Everything() => new()
    {
        General = new()
        {
            ComputerName = "PC-LAB", ProductKey = "ABCDE-12345-ABCDE-12345-ABCDE",
            BypassWindows11Requirements = true, BypassNetworkRequirement = true,
            Keyboards = ["0416:00010416", "0409:00000409"],
        },
        DiskAndPe = new() { DriverPaths = [@"D:\Drivers\IRST"] },
        AccountsAndNetwork = new()
        {
            Mode = UnattendAccountMode.LocalAccounts,
            Accounts =
            [
                new() { Name = "Admin", Password = "p@ss \"word' & <1>" },
                new() { Name = "João", DisplayName = "João da Silva", Administrator = false },
            ],
            PasswordExpiration = UnattendPasswordExpiration.Days,
            Lockout = UnattendLockoutMode.Custom,
            Wifi = new() { Mode = UnattendWifiMode.Configure, Ssid = "Casa d'Ana", Password = "12345678", Hidden = true, Authentication = UnattendWifiAuthentication.Wpa3 },
            VirtualBoxGuestAdditions = true, VmwareTools = true, VirtIoGuestTools = true, ParallelsTools = true,
            DisableCoreIsolation = true,
        },
        Appearance = new()
        {
            HiddenFiles = UnattendHiddenFiles.ShowAll, ShowFileExtensions = true, ClassicContextMenu = true,
            LaunchToThisPc = true, ShowEndTask = true, TaskbarSearch = UnattendSearchMode.Hide,
            TaskbarIcons = UnattendPinMode.RemoveAll, StartPins = UnattendPinMode.RemoveAll, DisableWidgets = true,
            HideTaskViewButton = true, LeftTaskbar = true, DisableBingResults = true, Theme = UnattendTheme.Dark,
            VisualEffects = UnattendVisualEffects.Custom, CustomEffects = ["FontSmoothing"],
            CustomizeDesktopIcons = true, DesktopIcons = [UnattendAppCatalog.DesktopIcons[0].Id],
            CustomizeStartFolders = true, StartFolders = [UnattendAppCatalog.StartFolders[0].Id],
            AccentColor = "#0078D4", DisableTransparency = true, ShowClockSeconds = true, AutoHideTaskbar = true,
            Wallpaper = new() { Files = ["wallpapers/a.jpg", "wallpapers/b.jpg"], Shuffle = true, LockChanges = true },
        },
        System = new()
        {
            Tweaks = [.. UnattendCatalogs.Tweaks.Select(t => t.Id)],
            NumLock = UnattendLockKey.On, CapsLock = UnattendLockKey.Disabled,
            StickyKeys = UnattendStickyKeys.Disabled,
            PowerPlan = UnattendPowerPlan.Balanced, PowerTimeouts = new() { DisplayOnAc = 15 },
            Dns = new() { Preset = UnattendDnsPreset.Quad9 }, AutomaticTime = true, AutomaticTimeZone = true,
            Oem = new() { Manufacturer = "Fulano", Model = "PC" },
            EnvironmentVariables = [new("TOOLS", @"C:\Tools", true), new("EDITOR", "notepad")],
            FileAssociations = [new(".txt", "txtfile")],
            NetworkDrives = [new("Z:", @"\\servidor\dados", "Dados")],
            Terminal = new() { DefaultProfile = "PowerShell", FontSize = 12 },
        },
        AppsAndScripts = new()
        {
            RemovedApps = [.. UnattendAppCatalog.Bloatware.Select(a => a.Id)],
            Scripts =
            [
                new(UnattendScriptStage.System, UnattendScriptType.Cmd, "echo \"a & b\" > %TEMP%\\x.txt"),
                new(UnattendScriptStage.DefaultUser, UnattendScriptType.Ps1, "Write-Output 'd'"),
                new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, "$x = @\"\n<tag attr=\"1\">&amp;</tag>\n\"@\n]]>"),
                new(UnattendScriptStage.UserOnce, UnattendScriptType.Ps1, "Write-Output \"aspas\""),
            ],
            RestartExplorer = true,
            AppLockerPolicyXml = "<AppLockerPolicy Version=\"1\" />",
            ExtraComponents = [new("Microsoft-Windows-Shell-Setup", "specialize", "<RegisteredOwner>Lab</RegisteredOwner>")],
        },
    };

    public static XDocument Build(UnattendPlan plan) => XDocument.Parse(UnattendXmlBuilder.Build(plan));

    public static XElement? Settings(XDocument doc, string pass) =>
        doc.Root!.Elements(U + "settings").SingleOrDefault(s => (string?)s.Attribute("pass") == pass);

    /// <summary>Arquivos embutidos, por nome.</summary>
    public static Dictionary<string, string> Files(XDocument doc) =>
        doc.Root!.Elements(UnattendXmlBuilder.Extensions + "Extensions")
            .Elements(UnattendXmlBuilder.Extensions + "File")
            .ToDictionary(f => Path.GetFileName(((string)f.Attribute("path")!).Replace('\\', Path.DirectorySeparatorChar)), f => f.Value);
}
