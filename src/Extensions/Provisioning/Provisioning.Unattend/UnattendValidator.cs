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
        CheckDisk(plan, Error, Warn);
        CheckAccounts(plan, Error, Warn);
        CheckSystem(plan, Error);
        if (plan.Appearance.ClassicContextMenu)
            Warn("appearance.classicContextMenu", "Classic context menu is no longer supported on recent Windows 11 updates and is ignored.");
        CheckApps(plan, Error);

        // Limites que só aparecem ao montar o arquivo (ex.: linha longa demais no script do PE).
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
            plan.General.ComputerName, plan.DiskAndPe.CustomPeScript, plan.DiskAndPe.CustomDiskpartScript,
            a.BuiltinAdministratorPassword, a.Wifi.Ssid, a.Wifi.Password,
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

    private static void CheckDisk(UnattendPlan plan, Report error, Action<string, string> warn)
    {
        var d = plan.DiskAndPe;

        if (d.DriverPaths.Any(p => string.IsNullOrWhiteSpace(p) || p.AsSpan().ContainsAny(InvalidDriverPathChars)))
            error("disk.driverPath", "Each driver path must be non-empty and cannot contain line breaks or quotes.");

        if (d.PeMode is UnattendPeMode.GeneratedScript or UnattendPeMode.CustomScript
            && plan.AppsAndScripts.ExtraComponents.Any(c => c.Pass == "windowsPE"))
        {
            error("disk.components", "Custom windowsPE components cannot be combined with a Windows PE .cmd script.");
        }

        if (d.PeMode == UnattendPeMode.CustomScript && d.CustomPeScript.Trim().Length == 0)
            error("disk.peScript", "The custom Windows PE script is empty.");

        if (d.AskTargetDisk && d.PeMode == UnattendPeMode.Native)
            warn("disk.askIgnored", "Native Windows Setup cannot ask which disk to use; use Automatic script (.cmd).");

        if (d.PeMode == UnattendPeMode.Native)
        {
            if (d.DiskIndex < 0)
                error("disk.index", "The disk index cannot be negative.");
            if (d.Layout == UnattendPartitionLayout.Automatic)
                error("disk.nativeLayout", "Native Windows Setup requires an explicit GPT or MBR layout; use Automatic script (.cmd) for runtime detection.");
            if (plan.General.Architecture == UnattendArchitecture.Arm64 && d.Layout == UnattendPartitionLayout.Mbr)
                error("disk.layout", "ARM64 computers boot only in UEFI mode; use GPT.");
            if (d.SystemPartitionMb is < 100 or > 4096)
                error("disk.systemSize", "The system partition must have between 100 and 4096 MB.");
            if (d.Recovery == UnattendRecoveryMode.Partition && d.RecoveryPartitionMb is < 300 or > 20000)
                error("disk.recoverySize", "The recovery partition must have between 300 and 20000 MB.");
            warn("disk.wipe", "Windows Setup will erase the selected disk without asking.");
            if (UnattendWinPeScriptBuilder.NeedsTargetDiskScript(d))
                warn("disk.safetyIgnored", "Native Windows Setup ignores the empty, fixed and SATA/NVMe disk checks; use Automatic script (.cmd) to enforce them.");
            return;
        }

        if (d.PeMode != UnattendPeMode.GeneratedScript)
            return;

        if (d.AskTargetDisk && d.CustomDiskpartScript.Trim().Length > 0)
            error("disk.askCustom", "Choosing the disk during installation cannot be combined with an own diskpart script.");
        if (!d.AskTargetDisk && d.DiskIndex < 0)
            error("disk.index", "The disk index cannot be negative.");
        if (plan.General.Architecture == UnattendArchitecture.Arm64 && d.Layout == UnattendPartitionLayout.Mbr)
            error("disk.layout", "ARM64 computers boot only in UEFI mode; use GPT.");

        var script = d.CustomDiskpartScript.Trim();
        if (script.Length == 0)
        {
            if (d.SystemPartitionMb is < 100 or > 4096)
                error("disk.systemSize", "The system partition must have between 100 and 4096 MB.");
            if (d.Recovery == UnattendRecoveryMode.Partition && d.RecoveryPartitionMb is < 300 or > 20000)
                error("disk.recoverySize", "The recovery partition must have between 300 and 20000 MB.");
            if (!d.RequireEmptyDisk && !d.AskTargetDisk)
                warn("disk.wipe", "Windows Setup will erase the selected disk without asking.");
            return;
        }

        var lines = UnattendWinPeScriptBuilder.SplitLines(script)
            .Select(l => l.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant())
            .ToList();
        foreach (var letter in new[] { "W", "S" })
        {
            if (!lines.Contains($"ASSIGNLETTER={letter}"))
                error("disk.diskpartLetters", "The diskpart script must contain 'ASSIGN LETTER={0}'.", letter);
        }

        if (d.Layout == UnattendPartitionLayout.Mbr && lines.Contains("CONVERTGPT"))
            error("disk.layoutConflict", "The diskpart script converts the disk to GPT, but the selected layout is MBR.");
        warn("disk.wipe", "The custom diskpart script runs without safety checks.");
    }

    private static void CheckSystem(UnattendPlan plan, Report error)
    {
        var s = plan.System;
        if (s.PagingFile == UnattendPagingFileMode.Custom && (s.PagingInitialMb < 16 || s.PagingMaximumMb < s.PagingInitialMb))
            error("system.paging", "The paging file maximum size must be greater than or equal to the initial size (at least 16 MB).");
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
