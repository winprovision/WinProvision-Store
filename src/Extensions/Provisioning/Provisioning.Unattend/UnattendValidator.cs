using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Barra, antes da exportação, o que faria o Windows Setup falhar no meio da instalação.</summary>
public static partial class UnattendValidator
{
    private static readonly SearchValues<char> InvalidDriverPathChars = SearchValues.Create("\r\n\"");
    private static readonly SearchValues<char> InvalidComputerChars = SearchValues.Create("{|}~[\\]^':;<=>?@!\"#$%`()+/.,*&");
    private static readonly SearchValues<char> InvalidAccountChars = SearchValues.Create("/\\[]:;|=,+*?<>\"%@");
    private static readonly string[] ReservedNames =
        ["administrator", "guest", "defaultaccount", "system", "network service", "local service", "none", "wdagutilityaccount"];

    [GeneratedRegex("^([A-Z0-9]{5}-){4}[A-Z0-9]{5}$", RegexOptions.IgnoreCase)]
    private static partial Regex ProductKeyPattern();

    [GeneratedRegex("^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$")]
    private static partial Regex LanguagePattern();

    [GeneratedRegex("^[0-9a-fA-F]{4}:([0-9a-fA-F]{8}|\\{[0-9A-Fa-f-]{36}\\}\\{[0-9A-Fa-f-]{36}\\})$")]
    private static partial Regex KeyboardPattern();

    [GeneratedRegex("^[A-Za-z0-9 ._()+-]+$")]
    private static partial Regex TimeZonePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9-]*$")]
    private static partial Regex ComponentPattern();

    private delegate void Report(string code, string message, params string[] args);

    public static UnattendValidationResult Validate(UnattendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var errors = new List<UnattendIssue>();
        var warnings = new List<UnattendIssue>();
        void Error(string code, string message, params string[] args) => errors.Add(Issue(code, message, args));
        void Warn(string code, string message) => warnings.Add(new(code, message));

        static UnattendIssue Issue(string code, string message, string[] args) =>
            args.Length == 0 ? new(code, message) : UnattendIssue.Format(code, message, args);

        CheckCharacters(plan, Error);
        CheckGeneral(plan, Error, Warn);
        CheckDisk(plan, Error);
        CheckAccounts(plan, Error, Warn);
        if (plan.Appearance.ClassicContextMenu)
            Warn("appearance.classicContextMenu", "Classic context menu is no longer supported on recent Windows 11 updates and is ignored.");
        CheckMachine(plan, Error);
        if (plan.Appearance.AccentColor.Length > 0 && !UnattendAppearanceBuilder.IsHexColor(plan.Appearance.AccentColor))
            Error("appearance.accentColor", "The accent color must look like #RRGGBB.");
        CheckUserResources(plan, Error);
        var wallpaper = plan.Appearance.Wallpaper;
        if (wallpaper.Files.Any(p => string.IsNullOrWhiteSpace(p) || Path.IsPathRooted(p) || p.Contains(':')
                || p.Any(char.IsControl) || p.Split('/', '\\').Contains(".."))
            || wallpaper.SlideshowMinutes is < 1 or > 1440)
            Error("appearance.wallpaper", "Wallpaper needs relative image paths and an interval from 1 to 1440 minutes.");
        CheckApps(plan, Error);

        // Limites que só aparecem ao montar o arquivo (ex.: fragmento XML inválido).
        if (errors.Count == 0)
        {
            try
            {
                UnattendXmlBuilder.Serialize(UnattendXmlBuilder.BuildDocument(plan));
            }
            catch (Exception ex) when (ex is UnattendException or XmlException or ArgumentException)
            {
                Error("build", ex.Message);
            }
        }

        return new(errors, warnings);
    }

    private static void CheckCharacters(UnattendPlan plan, Report error)
    {
        var a = plan.AccountsAndNetwork;
        IEnumerable<string> texts =
        [
            plan.General.ComputerName,
            a.BuiltinAdministratorPassword, a.Wifi.Ssid, a.Wifi.Password,
            plan.System.Oem.Manufacturer, plan.System.Oem.Model, plan.System.Oem.SupportUrl, plan.System.Oem.SupportPhone,
            .. a.Accounts.SelectMany(x => new[] { x.Name, x.DisplayName, x.Password }),
            .. plan.AppsAndScripts.Scripts.Select(s => s.Content),
        ];

        foreach (var text in texts)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (XmlConvert.IsXmlChar(text[i]))
                    continue;
                if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                {
                    i++;
                    continue;
                }

                error("xml.chars", "A text field contains a character that is not allowed in XML.");
                return;
            }
        }
    }

    private static void CheckGeneral(UnattendPlan plan, Report error, Action<string, string> warn)
    {
        var g = plan.General;

        if (g.DisplayLanguage.Length > 0)
        {
            if (!LanguagePattern().IsMatch(g.DisplayLanguage))
                error("general.language", "Invalid display language '{0}'.", g.DisplayLanguage);
            if (g.Keyboards.Count == 0 || g.Keyboards.Any(k => !KeyboardPattern().IsMatch(k)))
                error("general.keyboard", "Choose at least one keyboard in the LCID:KLID format.");
        }

        if (g.TimeZone.Length > 0 && !TimeZonePattern().IsMatch(g.TimeZone))
            error("general.timeZone", "Invalid time zone '{0}'.", g.TimeZone);

        if (UnattendCatalogs.Editions.All(e => e.Id != g.Edition))
            error("general.edition", "Unknown Windows edition '{0}'.", g.Edition);

        var name = g.ComputerName;
        if (name.Length > 0 && (name.Length > 15 || name.All(char.IsAsciiDigit) || name.Any(char.IsWhiteSpace)
            || name.AsSpan().ContainsAny(InvalidComputerChars)))
        {
            error("general.computerName", "The computer name must have up to 15 characters, without spaces or symbols, and not only digits.");
        }

        if (g.ProductKey.Length > 0 && !ProductKeyPattern().IsMatch(g.ProductKey))
            error("general.productKey", "The product key must look like XXXXX-XXXXX-XXXXX-XXXXX-XXXXX.");

        if (g.Architecture == UnattendArchitecture.X86)
            warn("general.x86", "Windows 11 has no 32-bit edition; use x86 only for Windows 10 images.");
    }

    private static void CheckDisk(UnattendPlan plan, Report error)
    {
        var d = plan.DiskAndPe;

        if (d.DriverPaths.Any(p => string.IsNullOrWhiteSpace(p) || p.AsSpan().ContainsAny(InvalidDriverPathChars)))
            error("disk.driverPath", "Each driver path must be non-empty and cannot contain line breaks or quotes.");

    }

    private static void CheckMachine(UnattendPlan plan, Report error)
    {
        var s = plan.System;
        var t = s.PowerTimeouts;
        if (new[] { t.DisplayOnAc, t.DisplayOnBattery, t.SleepOnAc, t.SleepOnBattery }.Any(m => m is < 0 or > 1440))
            error("system.powerTimeouts", "Screen and sleep times must be between 0 and 1440 minutes.");

        if (s.Dns.Preset == UnattendDnsPreset.Custom
            && (!UnattendMachineSettingsBuilder.IsDnsAddress(s.Dns.Primary)
                || (s.Dns.Secondary.Length > 0 && !UnattendMachineSettingsBuilder.IsDnsAddress(s.Dns.Secondary))))
            error("system.dns", "Custom DNS needs valid IP addresses.");

        if (new[] { s.Oem.Manufacturer, s.Oem.Model, s.Oem.SupportUrl, s.Oem.SupportPhone }
            .Any(v => v.Length > 128 || v.Any(char.IsControl)))
            error("system.oem", "Manufacturer information accepts one line of up to 128 characters.");
    }

    private static void CheckUserResources(UnattendPlan plan, Report error)
    {
        var s = plan.System;
        if (s.EnvironmentVariables.Any(v => string.IsNullOrWhiteSpace(v.Name) || v.Name.Length > 255 || v.Name.Contains('=')
                || v.Name.Any(char.IsControl) || v.Value.Any(char.IsControl))
            || Repeats(s.EnvironmentVariables.Select(v => $"{v.Machine}:{v.Name}")))
            error("system.environment", "Environment variables need a unique name without '=' and a one-line value.");

        if (s.FileAssociations.Any(a => a.Extension is not ['.', _, ..] || a.Extension.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '\\' or '/')
                || string.IsNullOrWhiteSpace(a.ProgId) || a.ProgId.Any(char.IsControl) || a.ApplicationName.Any(char.IsControl))
            || Repeats(s.FileAssociations.Select(a => a.Extension)))
            error("system.associations", "Each file association needs a unique extension like .txt and a ProgID.");

        if (s.NetworkDrives.Any(d => d.Letter is not [var letter, ':'] || char.ToUpperInvariant(letter) is < 'D' or > 'Z'
                || !IsShare(d.Path) || d.Label.Any(char.IsControl))
            || Repeats(s.NetworkDrives.Select(d => d.Letter)))
            error("system.drives", "Network drives need a unique letter from D: to Z: and a \\\\server\\share path.");

        var t = s.Terminal;
        if (t.FontSize is < 8 or > 32 || new[] { t.DefaultProfile, t.ColorScheme, t.FontFace }.Any(v => v.Any(char.IsControl)))
            error("system.terminal", "Terminal font size must be between 8 and 32, in one-line texts.");

        static bool Repeats(IEnumerable<string> values) =>
            values.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);

        static bool IsShare(string path)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal))
                return false;
            var parts = path[2..].TrimEnd('\\').Split('\\');
            return parts.Length >= 2 && parts.All(p => p.Length > 0 && p is not "." and not ".."
                && !p.Any(ch => char.IsControl(ch) || ch is '"' or '*' or '?' or '<' or '>' or '|' or ':' or '/'));
        }
    }

    private static void CheckAccounts(UnattendPlan plan, Report error, Action<string, string> warn)
    {
        var a = plan.AccountsAndNetwork;

        if (a.Mode == UnattendAccountMode.LocalAccounts)
        {
            foreach (var account in a.Accounts)
            {
                var name = account.Name;
                if (string.IsNullOrWhiteSpace(name))
                    error("accounts.empty", "A local account has no name.");
                else if (name != name.Trim() || name.Length > 20 || name.EndsWith('.')
                    || name.AsSpan().ContainsAny(InvalidAccountChars)
                    || ReservedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    error("accounts.name", "'{0}' is not a valid local account name.", name);
                else if (string.Equals(name, plan.General.ComputerName, StringComparison.OrdinalIgnoreCase))
                    error("accounts.computerName", "The account '{0}' cannot have the same name as the computer.", name);
            }

            if (a.Accounts.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                error("accounts.duplicate", "Local account names must be unique.");

            var builtin = a.AutoLogon == UnattendAutoLogonMode.BuiltinAdministrator;
            if (!builtin && !a.Accounts.Any(x => x.Administrator))
                error("accounts.administrator", "Add at least one local administrator account.");

            if (a.Accounts.Any(x => x.Password.Length == 0) || (builtin && a.BuiltinAdministratorPassword.Length == 0))
                warn("accounts.emptyPassword", "An account has an empty password.");
            if (!a.ObscurePasswords)
                warn("accounts.plainText", "Passwords are stored in plain text in the answer file.");
        }

        if (a.PasswordExpiration == UnattendPasswordExpiration.Days && a.PasswordMaxAgeDays is < 1 or > 999)
            error("accounts.passwordAge", "The password age must be between 1 and 999 days.");
        if (a.Lockout == UnattendLockoutMode.Custom
            && (a.LockoutThreshold is < 0 or > 999 || a.LockoutDurationMinutes is < 1 or > 99999
                || a.LockoutWindowMinutes < 1 || a.LockoutWindowMinutes > a.LockoutDurationMinutes))
        {
            error("accounts.lockout", "Invalid lockout values; the observation window cannot exceed the duration.");
        }

        var wifi = a.Wifi;
        if (wifi.Mode == UnattendWifiMode.Configure)
        {
            if (wifi.Ssid.Length == 0 || Encoding.UTF8.GetByteCount(wifi.Ssid) > 32)
                error("wifi.ssid", "The Wi-Fi network name must have between 1 and 32 bytes.");
            if (wifi.Authentication != UnattendWifiAuthentication.Open && wifi.Password.Length is < 8 or > 63)
                error("wifi.password", "The Wi-Fi password must have between 8 and 63 characters.");
        }
        else if (wifi.Mode == UnattendWifiMode.ProfileXml)
        {
            CheckXml(wifi.ProfileXml, "WLANProfile", "wifi.profile", "Wi-Fi profile", error);
        }
    }

    private static void CheckApps(UnattendPlan plan, Report error)
    {
        var apps = plan.AppsAndScripts;

        if (apps.Scripts.Any(s => string.IsNullOrWhiteSpace(s.Content)))
            error("scripts.empty", "A custom script is empty.");

        if (apps.AppLockerPolicyXml.Trim().Length > 0)
            CheckXml(apps.AppLockerPolicyXml, "AppLockerPolicy", "apps.appLocker", "AppLocker policy", error);

        foreach (var component in apps.ExtraComponents)
        {
            if (!ComponentPattern().IsMatch(component.Name) || !UnattendCatalogs.ComponentPasses.Contains(component.Pass))
            {
                error("apps.component", "Invalid extra component '{0}' in pass '{1}'.", component.Name, component.Pass);
                continue;
            }

            try
            {
                var root = UnattendXmlBuilder.ParseFragment(component.Xml);
                if (!root.HasElements || root.Descendants().Any(e => e.Name.LocalName is "settings" or "component"))
                    error("apps.component", "The XML of '{0}' must contain only the component's own elements.", component.Name);
            }
            catch (XmlException)
            {
                error("apps.component", "The XML of '{0}' is not well-formed.", component.Name);
            }
        }
    }

    private static void CheckXml(string xml, string root, string code, string label, Report error)
    {
        try
        {
            if (UnattendXmlBuilder.ParseXml(xml).Root?.Name.LocalName != root)
                error(code, "The {0} XML must have a '{1}' root element.", label, root);
        }
        catch (XmlException)
        {
            error(code, "The {0} XML is not well-formed.", label);
        }
    }
}
