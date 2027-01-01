namespace WinProvision.Providers.Provisioning.Unattend;

public sealed record UnattendPreset(string Id, string Name, string Description, Func<UnattendPlan> Create);

public static class UnattendPresets
{
    public const string Default = "default";
    public const string Corporate = "corporate";
    public const string VirtualMachine = "vm";

    public static IReadOnlyList<UnattendPreset> All { get; } =
    [
        new(Default, "Default", "Local administrator account with Express settings turned off.", CreateDefault),
        new(Corporate, "Corporate / IT", "Password expiration and account lockout.", CreateCorporate),
        new(VirtualMachine, "VM / Testing", "Skips Windows 11 and network requirements and the Wi-Fi screen.", CreateVirtualMachine),
    ];

    public static UnattendPreset? Find(string id) =>
        All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase));

    private static UnattendPlan CreateDefault() => new()
    {
        AccountsAndNetwork = new()
        {
            Mode = UnattendAccountMode.LocalAccounts,
            Accounts = [new() { Name = "Admin", DisplayName = "Admin" }],
        },
        System = new() { PreventDeviceEncryption = true },
    };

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
        };
    }

    private static UnattendPlan CreateVirtualMachine()
    {
        var plan = CreateDefault();
        return plan with
        {
            General = new() { BypassWindows11Requirements = true, BypassNetworkRequirement = true },
            AccountsAndNetwork = plan.AccountsAndNetwork with
            {
                Wifi = new() { Mode = UnattendWifiMode.Skip },
            },
        };
    }
}
