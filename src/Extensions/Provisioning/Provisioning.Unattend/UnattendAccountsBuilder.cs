// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Xml.Linq;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;
using static WinProvision.Providers.Provisioning.Unattend.UnattendBuildContext;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Contas locais, políticas de senha e o pass <c>oobeSystem</c>.</summary>
internal static class UnattendAccountsBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var autoLogon = c.Accounts.Mode == UnattendAccountMode.LocalAccounts && c.Accounts.AutoLogon != UnattendAutoLogonMode.None;
        if (autoLogon)
            c.FirstLogon.Add(@"Set-ItemProperty -LiteralPath 'Registry::HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name 'AutoLogonCount' -Type 'DWord' -Force -Value 0;");

        // Apaga as cópias do arquivo de resposta, que contêm senhas (de contas ou do Wi-Fi embutido).
        if (autoLogon || c.Accounts.Wifi.Mode is UnattendWifiMode.Configure or UnattendWifiMode.ProfileXml)
            c.FirstLogon.Add(@"Remove-Item -LiteralPath 'C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\Panther\Unattend\unattend.xml' -Force -ErrorAction 'SilentlyContinue' -Verbose;");

        if (c.Accounts.PasswordExpiration == UnattendPasswordExpiration.Never)
            c.System.Add("net.exe accounts /maxpwage:UNLIMITED;");
        else if (c.Accounts.PasswordExpiration == UnattendPasswordExpiration.Days)
            c.System.Add(Invariant($"net.exe accounts /maxpwage:{c.Accounts.PasswordMaxAgeDays};"));

        if (c.Accounts.Lockout == UnattendLockoutMode.Disabled)
            c.System.Add("net.exe accounts /lockoutthreshold:0;");
        else if (c.Accounts.Lockout == UnattendLockoutMode.Custom)
            c.System.Add(Invariant($"net.exe accounts /lockoutthreshold:{c.Accounts.LockoutThreshold} /lockoutduration:{c.Accounts.LockoutDurationMinutes} /lockoutwindow:{c.Accounts.LockoutWindowMinutes};"));

        if (c.General.BypassNetworkRequirement)
            c.MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE", "BypassNRO", 1);

        if (c.Accounts.DisableCoreIsolation)
        {
            c.MachineRegistry(@"System\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", 0);
            c.MachineRegistry(@"System\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0);
        }
    }

    internal static IEnumerable<XElement?> BuildOobe(UnattendBuildContext c, List<string> firstLogonCommands)
    {
        var international = c.General.DisplayLanguage.Length == 0
            ? null
            : c.Component("Microsoft-Windows-International-Core",
                E("InputLocale", string.Join(';', c.General.Keyboards)),
                E("SystemLocale", c.General.DisplayLanguage),
                E("UILanguage", c.General.DisplayLanguage),
                E("UserLocale", c.General.DisplayLanguage));

        var oobe = new List<XElement>();
        if (c.Plan.System.ExpressSettings != UnattendExpressSettings.Interactive)
            oobe.Add(E("ProtectYourPC", c.Plan.System.ExpressSettings == UnattendExpressSettings.EnableAll ? "1" : "3"));
        oobe.Add(E("HideEULAPage", "true"));
        oobe.Add(E("HideOEMRegistrationScreen", "true"));
        if (c.Accounts.Mode == UnattendAccountMode.LocalAccounts)
            oobe.Add(E("HideLocalAccountScreen", "true"));
        if (c.Accounts.Wifi.Mode is UnattendWifiMode.Interactive or UnattendWifiMode.Skip)
            oobe.Add(E("HideWirelessSetupInOOBE", c.Accounts.Wifi.Mode == UnattendWifiMode.Skip ? "true" : "false"));
        oobe.Add(E("HideOnlineAccountScreens", c.Accounts.Mode == UnattendAccountMode.InteractiveMicrosoft ? "false" : "true"));

        XElement? userAccounts = null;
        XElement? autoLogon = null;
        if (c.Accounts.Mode == UnattendAccountMode.LocalAccounts)
        {
            var builtin = c.Accounts.AutoLogon == UnattendAutoLogonMode.BuiltinAdministrator;
            var local = c.Accounts.Accounts.Count == 0 ? null : E("LocalAccounts", c.Accounts.Accounts.Select(account =>
                new XElement(Ns + "LocalAccount",
                    new XAttribute(Wcm + "action", "add"),
                    E("Name", account.Name),
                    E("DisplayName", account.DisplayName.Length > 0 ? account.DisplayName : account.Name),
                    E("Group", account.Administrator ? "Administrators" : "Users"),
                    Password(c, UnattendPasswordEncoder.PasswordSuffix, account.Password))));
            userAccounts = E("UserAccounts",
                builtin ? Password(c, UnattendPasswordEncoder.AdministratorPasswordSuffix, c.Accounts.BuiltinAdministratorPassword) : null,
                local);

            if (c.Accounts.AutoLogon != UnattendAutoLogonMode.None)
            {
                var first = builtin ? null : c.Accounts.Accounts.First(a => a.Administrator);
                autoLogon = E("AutoLogon",
                    E("Username", first?.Name ?? "Administrator"),
                    E("Enabled", "true"),
                    E("LogonCount", "1"),
                    Password(c, UnattendPasswordEncoder.PasswordSuffix, first?.Password ?? c.Accounts.BuiltinAdministratorPassword));
            }
        }

        return
        [
            international,
            c.Component("Microsoft-Windows-Shell-Setup",
                userAccounts,
                autoLogon,
                E("OOBE", oobe),
                Commands("FirstLogonCommands", "SynchronousCommand", "CommandLine", firstLogonCommands)),
        ];
    }

    private static XElement Password(UnattendBuildContext c, string element, string password) => E(element,
        E("Value", c.Accounts.ObscurePasswords ? UnattendPasswordEncoder.Encode(password, element) : password),
        E("PlainText", c.Accounts.ObscurePasswords ? "false" : "true"));
}
