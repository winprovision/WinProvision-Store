namespace WinProvision.Providers.Provisioning.Unattend;

public sealed record UnattendPreset(string Id, string Name, string Description, Func<UnattendPlan> Create);

public static class UnattendPresets
{
    public const string Default = "default";
    public const string Clean = "clean";
    public const string Corporate = "corporate";
    public const string VirtualMachine = "vm";

    public static IReadOnlyList<UnattendPreset> All { get; } =
    [
        new(Default, "Default", "Installs by script on an empty disk 0; local Admin account, recommended app removal and WinProvision at first logon.", CreateDefault),
        new(Clean, "Clean / Privacy", "Removes recommended apps, disables suggestions, widgets and web search.", CreateClean),
        new(Corporate, "Corporate / IT", "Password expiration, account lockout, restrained updates and WinProvision at first logon.", CreateCorporate),
        new(VirtualMachine, "VM / Testing", "Wipes disk 0 without asking, skips Windows 11 requirements and installs guest tools.", CreateVirtualMachine),
    ];

    public static UnattendPreset? Find(string id) =>
        All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase));

    private static List<string> Recommended() =>
        [.. UnattendAppCatalog.Bloatware.Where(app => app.Recommended).Select(app => app.Id)];

    private static UnattendScript WinProvisionScript() =>
        new(UnattendScriptStage.FirstLogon, UnattendScriptType.Ps1, UnattendFirstLogonBuilder.BuildWinProvisionSnippet());

    private static UnattendPlan CreateDefault() => new()
    {
        AccountsAndNetwork = new()
        {
            Mode = UnattendAccountMode.LocalAccounts,
            Accounts = [new() { Name = "Admin", DisplayName = "Admin" }],
        },
        System = new() { Tweaks = ["PreventDeviceEncryption"] },
        AppsAndScripts = new() { RemovedApps = Recommended(), Scripts = [WinProvisionScript()] },
    };

    private static UnattendPlan CreateClean()
    {
        var plan = CreateDefault();
        return plan with
        {
            Appearance = new()
            {
                ShowFileExtensions = true,
                LaunchToThisPc = true,
                DisableWidgets = true,
                DisableBingResults = true,
                TaskbarSearch = UnattendSearchMode.Icon,
                StartPins = UnattendPinMode.RemoveAll,
            },
            System = new() { Tweaks = ["PreventDeviceEncryption", "DisableAppSuggestions", "HideEdgeFirstRun", "DisableEdgeStartupBoost", "DeleteEdgeDesktopIcon"] },
            AppsAndScripts = plan.AppsAndScripts with { Scripts = [], RestartExplorer = true },
        };
    }

    private static UnattendPlan CreateCorporate()
    {
        var plan = CreateDefault();
        return plan with
        {
            AccountsAndNetwork = plan.AccountsAndNetwork with
            {
                PasswordExpiration = UnattendPasswordExpiration.Days,
                PasswordMaxAgeDays = 90,
                Lockout = UnattendLockoutMode.Custom,
            },
            Appearance = new() { ShowFileExtensions = true, DisableWidgets = true },
            System = new() { Tweaks = ["PreventDeviceEncryption", "DisableAppSuggestions", "EnableLongPaths", "HideEdgeFirstRun", "PreventAutomaticReboot", "PreventDeviceApps"] },
        };
    }

    private static UnattendPlan CreateVirtualMachine()
    {
        var plan = CreateDefault();
        return plan with
        {
            General = new() { BypassWindows11Requirements = true, BypassNetworkRequirement = true },
            DiskAndPe = new() { PeMode = UnattendPeMode.GeneratedScript, Layout = UnattendPartitionLayout.Gpt, RequireEmptyDisk = false },
            AccountsAndNetwork = plan.AccountsAndNetwork with
            {
                Wifi = new() { Mode = UnattendWifiMode.Skip },
                VirtualBoxGuestAdditions = true,
                VmwareTools = true,
                VirtIoGuestTools = true,
                ParallelsTools = true,
            },
            Appearance = new() { ShowFileExtensions = true },
            AppsAndScripts = new(),
        };
    }
}
