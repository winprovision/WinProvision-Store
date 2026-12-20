// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Plano → <c>autounattend.xml</c>. Só usa <c>System.Xml.Linq</c>; nada de XML por concatenação.</summary>
public static class UnattendXmlBuilder
{
    public static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    public static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>Scripts embutidos; o Setup ignora elementos de outro namespace.</summary>
    public static readonly XNamespace Extensions = "urn:winprovision:unattend:v1";

    internal const string ScriptsFolder = @"C:\Windows\Setup\Scripts";
    internal const string WifiNamespace = "http://www.microsoft.com/networking/WLAN/profile/v1";
    private static readonly string[] LabConfigValues = ["BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck"];

    /// <summary>Valida e gera. Plano inválido lança <see cref="UnattendException"/>.</summary>
    public static string Build(UnattendPlan plan)
    {
        var validation = UnattendValidator.Validate(plan);
        return validation.IsValid
            ? Serialize(BuildDocument(plan))
            : throw new UnattendException(string.Join(Environment.NewLine, validation.Errors.Select(e => e.Message)));
    }

    /// <summary>UTF-8 sem BOM, com CRLF.</summary>
    public static byte[] BuildBytes(UnattendPlan plan) => new UTF8Encoding(false).GetBytes(Build(plan));

    internal static string Serialize(XDocument document)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\r\n" };
        using (var writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static XDocument BuildDocument(UnattendPlan plan) => new Context(plan).Build();

    /// <summary>Leitura sem DTD nem entidades externas (XXE).</summary>
    internal static XDocument ParseXml(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 5_000_000,
        };
        using var reader = XmlReader.Create(new StringReader(xml.Trim()), settings);
        return XDocument.Load(reader);
    }

    /// <summary>Elementos soltos de um componente extra, já no namespace do unattend.</summary>
    internal static XElement ParseFragment(string xml) =>
        ParseXml($"<root xmlns=\"{Ns.NamespaceName}\" xmlns:wcm=\"{Wcm.NamespaceName}\">{xml}</root>").Root!;

    internal static string PsQuote(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static XDocument WifiProfile(UnattendWifi wifi)
    {
        XNamespace w = WifiNamespace;
        var authentication = wifi.Authentication switch
        {
            UnattendWifiAuthentication.Wpa3 => "WPA3SAE",
            UnattendWifiAuthentication.Open => "open",
            _ => "WPA2PSK",
        };
        var open = wifi.Authentication == UnattendWifiAuthentication.Open;

        return new XDocument(new XElement(w + "WLANProfile",
            new XElement(w + "name", wifi.Ssid),
            new XElement(w + "SSIDConfig",
                new XElement(w + "SSID",
                    new XElement(w + "hex", Convert.ToHexString(Encoding.UTF8.GetBytes(wifi.Ssid))),
                    new XElement(w + "name", wifi.Ssid)),
                wifi.Hidden ? new XElement(w + "nonBroadcast", "true") : null),
            new XElement(w + "connectionType", "ESS"),
            new XElement(w + "connectionMode", wifi.ConnectAutomatically ? "auto" : "manual"),
            new XElement(w + "MSM", new XElement(w + "security",
                new XElement(w + "authEncryption",
                    new XElement(w + "authentication", authentication),
                    new XElement(w + "encryption", open ? "none" : "AES"),
                    new XElement(w + "useOneX", "false"),
                    wifi.Authentication == UnattendWifiAuthentication.Wpa3
                        ? new XElement(XNamespace.Get("http://www.microsoft.com/networking/WLAN/profile/v4") + "transitionMode", "true")
                        : null),
                open ? null : new XElement(w + "sharedKey",
                    new XElement(w + "keyType", "passPhrase"),
                    new XElement(w + "protected", "false"),
                    new XElement(w + "keyMaterial", wifi.Password))))));
    }

    private sealed class Context(UnattendPlan plan)
    {
        private readonly UnattendScriptSequence system = new("Specialize.ps1", "Running scripts to customize your Windows installation.", ScriptsFolder + @"\Specialize.log");
        private readonly UnattendScriptSequence defaultUser = new("DefaultUser.ps1", "Running scripts to modify the default user registry hive.", ScriptsFolder + @"\DefaultUser.log");
        private readonly UnattendScriptSequence firstLogon = new("FirstLogon.ps1", "Running scripts to finalize your Windows installation.", ScriptsFolder + @"\FirstLogon.log");
        private readonly UnattendScriptSequence userOnce = new("UserOnce.ps1", "Running scripts to configure this user account.", @"$env:TEMP\UserOnce.log");
        private readonly List<XElement> files = [];

        private UnattendGeneralSection General => plan.General;
        private UnattendDiskSection Disk => plan.DiskAndPe;
        private UnattendAccountsSection Accounts => plan.AccountsAndNetwork;

        private string WindowStyle => General.HidePowerShellWindows ? "Hidden" : "Normal";

        private string InvokeScript(string path) =>
            $"powershell.exe -WindowStyle \"{WindowStyle}\" -ExecutionPolicy \"Unrestricted\" -NoProfile -File \"{path}\"";

        private string Embed(string name, string content)
        {
            var path = $@"{ScriptsFolder}\{name}";
            files.Add(new XElement(Extensions + "File", new XAttribute("path", path), content.ReplaceLineEndings("\n")));
            return path;
        }

        private string EmbedResource(string name)
        {
            using var stream = typeof(Context).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Resource '{name}' not found.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Embed(name, reader.ReadToEnd());
        }

        public XDocument Build()
        {
            AddAccountSteps();
            AddWifiSteps();
            AddBloatwareSteps();
            AddSystemSteps();
            AddKeyboardSteps();
            AddAppearanceSteps();
            AddGuestTools();
            AddUserScripts();

            var windowsPe = BuildWindowsPe().ToList();
            var deploymentCommands = BuildSpecializeCommands();
            var firstLogonCommands = BuildFirstLogonCommands();

            var root = new XElement(Ns + "unattend",
                new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName),
                Pass("windowsPE", windowsPe),
                Pass("specialize", BuildSpecialize(deploymentCommands)),
                Pass("oobeSystem", BuildOobe(firstLogonCommands)));

            AddExtraComponents(root);

            // O plano vai junto (sem senhas) para que a importação devolva todas as opções.
            var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
            var extensions = new XElement(Extensions + "Extensions",
                files.Count > 0 ? new XElement(Extensions + "ExtractScript", ExtractScript) : null,
                files);
            root.Add(extensions);
            var stored = UnattendPlanStore.ToElement(plan, UnattendPlanStore.Hash(document));
            extensions.Add(stored);
            return document;
        }

        // ---- Estrutura ----

        private static XElement? Pass(string pass, IEnumerable<XElement?> components)
        {
            var list = components.OfType<XElement>().ToList();
            return list.Count == 0 ? null : new XElement(Ns + "settings", new XAttribute("pass", pass), list);
        }

        private XElement Component(string name, params object?[] content) => new(Ns + "component",
            new XAttribute("name", name),
            new XAttribute("processorArchitecture", General.Architecture.ToString().ToLowerInvariant()),
            new XAttribute("publicKeyToken", "31bf3856ad364e35"),
            new XAttribute("language", "neutral"),
            new XAttribute("versionScope", "nonSxS"),
            content);

        private static XElement E(string name, params object?[] content) => new(Ns + name, content);

        private static XElement? Commands(string container, string item, string leaf, IReadOnlyList<string> commands) =>
            commands.Count == 0
                ? null
                : new XElement(Ns + container, commands.Select((command, index) => new XElement(Ns + item,
                    new XAttribute(Wcm + "action", "add"),
                    E("Order", index + 1),
                    E(leaf, command))));

        // ---- windowsPE ----

        private IEnumerable<XElement?> BuildWindowsPe()
        {
            if (Disk.PeMode != UnattendPeMode.Interactive)
            {
                var script = Disk.PeMode == UnattendPeMode.CustomScript
                    ? UnattendWinPeScriptBuilder.SplitLines(Disk.CustomPeScript)
                    : UnattendWinPeScriptBuilder.Build(plan);
                return [Component("Microsoft-Windows-Setup",
                    Commands("RunSynchronous", "RunSynchronousCommand", "Path", UnattendWinPeScriptBuilder.ToRunCommands(script)))];
            }

            var commands = new List<string>();
            if (General.BypassWindows11Requirements)
            {
                commands.AddRange(LabConfigValues.Select(value =>
                    $"reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v {value} /t REG_DWORD /d 1 /f"));
            }

            var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.Id == General.Edition);
            var productKey = edition switch
            {
                { GenericKey.Length: > 0 } => Key(edition.GenericKey, "OnError"),
                _ when General.ProductKey.Length > 0 => Key(General.ProductKey.ToUpperInvariant(), "OnError"),
                { Id: UnattendCatalogs.FirmwareEdition } => E("ProductKey", E("WillShowUI", "Never")),
                _ => Key("00000-00000-00000-00000-00000", "Always"),
            };

            var international = General.DisplayLanguage.Length == 0
                ? null
                : Component("Microsoft-Windows-International-Core-WinPE", E("UILanguage", General.DisplayLanguage));

            return
            [
                international,
                Component("Microsoft-Windows-Setup",
                    E("UserData", productKey, E("AcceptEula", "true")),
                    E("UseConfigurationSet", General.UseDistributionShare ? "true" : "false"),
                    Commands("RunSynchronous", "RunSynchronousCommand", "Path", commands)),
            ];

            static XElement Key(string key, string ui) => E("ProductKey", E("Key", key), E("WillShowUI", ui));
        }

        // ---- specialize ----

        private List<string> BuildSpecializeCommands()
        {
            if (!userOnce.IsEmpty)
            {
                var path = Embed(userOnce.FileName, userOnce.Build());
                var command = InvokeScript(path).Replace("\"", "\\\"\"", StringComparison.Ordinal);
                defaultUser.Add($"reg.exe add \"HKU\\DefaultUser\\Software\\Microsoft\\Windows\\CurrentVersion\\RunOnce\" /v \"UnattendedSetup\" /t REG_SZ /d \"{command}\" /f;");
            }

            var defaultUserPath = defaultUser.IsEmpty ? null : Embed(defaultUser.FileName, defaultUser.Build());
            var systemPath = system.IsEmpty ? null : Embed(system.FileName, system.Build());

            var commands = new List<string>();
            if (systemPath is not null)
                commands.Add(InvokeScript(systemPath));
            if (defaultUserPath is not null)
            {
                commands.Add("reg.exe load \"HKU\\DefaultUser\" \"C:\\Users\\Default\\NTUSER.DAT\"");
                commands.Add(InvokeScript(defaultUserPath));
                commands.Add("reg.exe unload \"HKU\\DefaultUser\"");
            }

            return commands;
        }

        private List<string> BuildFirstLogonCommands() =>
            firstLogon.IsEmpty ? [] : [InvokeScript(Embed(firstLogon.FileName, firstLogon.Build()))];

        private IEnumerable<XElement?> BuildSpecialize(List<string> commands)
        {
            // Os arquivos embutidos são extraídos antes de qualquer comando que os use.
            if (files.Count > 0)
            {
                commands.Insert(0, $"powershell.exe -WindowStyle \"{WindowStyle}\" -NoProfile -Command \"$xml = [xml]::new(); $xml.Load('C:\\Windows\\Panther\\unattend.xml'); $sb = [scriptblock]::Create($xml.unattend.Extensions.ExtractScript); Invoke-Command $sb -ArgumentList $xml;\"");
            }

            var shell = new List<XElement>();
            if (General.ComputerName.Length > 0)
                shell.Add(E("ComputerName", General.ComputerName));
            if (General.ProductKey.Length > 0)
                shell.Add(E("ProductKey", General.ProductKey.ToUpperInvariant()));
            if (General.TimeZone.Length > 0)
                shell.Add(E("TimeZone", General.TimeZone));

            return
            [
                commands.Count == 0 ? null : Component("Microsoft-Windows-Deployment",
                    Commands("RunSynchronous", "RunSynchronousCommand", "Path", commands)),
                shell.Count == 0 ? null : Component("Microsoft-Windows-Shell-Setup", shell),
            ];
        }

        // ---- oobeSystem ----

        private IEnumerable<XElement?> BuildOobe(List<string> firstLogonCommands)
        {
            var international = General.DisplayLanguage.Length == 0
                ? null
                : Component("Microsoft-Windows-International-Core",
                    E("InputLocale", string.Join(';', General.Keyboards)),
                    E("SystemLocale", General.DisplayLanguage),
                    E("UILanguage", General.DisplayLanguage),
                    E("UserLocale", General.DisplayLanguage));

            var oobe = new List<XElement>();
            if (plan.System.ExpressSettings != UnattendExpressSettings.Interactive)
                oobe.Add(E("ProtectYourPC", plan.System.ExpressSettings == UnattendExpressSettings.EnableAll ? "1" : "3"));
            oobe.Add(E("HideEULAPage", "true"));
            if (Accounts.Wifi.Mode is UnattendWifiMode.Interactive or UnattendWifiMode.Skip)
                oobe.Add(E("HideWirelessSetupInOOBE", Accounts.Wifi.Mode == UnattendWifiMode.Skip ? "true" : "false"));
            oobe.Add(E("HideOnlineAccountScreens", Accounts.Mode == UnattendAccountMode.InteractiveMicrosoft ? "false" : "true"));

            XElement? userAccounts = null;
            XElement? autoLogon = null;
            if (Accounts.Mode == UnattendAccountMode.LocalAccounts)
            {
                var builtin = Accounts.AutoLogon == UnattendAutoLogonMode.BuiltinAdministrator;
                var local = Accounts.Accounts.Count == 0 ? null : E("LocalAccounts", Accounts.Accounts.Select(account =>
                    new XElement(Ns + "LocalAccount",
                        new XAttribute(Wcm + "action", "add"),
                        E("Name", account.Name),
                        E("DisplayName", account.DisplayName.Length > 0 ? account.DisplayName : account.Name),
                        E("Group", account.Administrator ? "Administrators" : "Users"),
                        Password(UnattendPasswordEncoder.PasswordSuffix, account.Password))));
                userAccounts = E("UserAccounts",
                    builtin ? Password(UnattendPasswordEncoder.AdministratorPasswordSuffix, Accounts.BuiltinAdministratorPassword) : null,
                    local);

                if (Accounts.AutoLogon != UnattendAutoLogonMode.None)
                {
                    var first = builtin ? null : Accounts.Accounts.First(a => a.Administrator);
                    autoLogon = E("AutoLogon",
                        E("Username", first?.Name ?? "Administrator"),
                        E("Enabled", "true"),
                        E("LogonCount", "1"),
                        Password(UnattendPasswordEncoder.PasswordSuffix, first?.Password ?? Accounts.BuiltinAdministratorPassword));
                }
            }

            return
            [
                international,
                Component("Microsoft-Windows-Shell-Setup",
                    userAccounts,
                    autoLogon,
                    E("OOBE", oobe),
                    Commands("FirstLogonCommands", "SynchronousCommand", "CommandLine", firstLogonCommands)),
            ];
        }

        private XElement Password(string element, string password) => E(element,
            E("Value", Accounts.ObscurePasswords ? UnattendPasswordEncoder.Encode(password, element) : password),
            E("PlainText", Accounts.ObscurePasswords ? "false" : "true"));

        private void AddExtraComponents(XElement root)
        {
            var order = UnattendCatalogs.ComponentPasses.ToList();
            foreach (var extra in plan.AppsAndScripts.ExtraComponents)
            {
                var settings = root.Elements(Ns + "settings").FirstOrDefault(s => (string?)s.Attribute("pass") == extra.Pass);
                if (settings is null)
                {
                    settings = new XElement(Ns + "settings", new XAttribute("pass", extra.Pass));
                    var next = root.Elements(Ns + "settings")
                        .FirstOrDefault(s => order.IndexOf((string)s.Attribute("pass")!) > order.IndexOf(extra.Pass));
                    if (next is not null)
                        next.AddBeforeSelf(settings);
                    else
                        root.Add(settings);
                }

                var component = settings.Elements(Ns + "component").FirstOrDefault(c => (string?)c.Attribute("name") == extra.Name);
                if (component is null)
                {
                    component = Component(extra.Name);
                    settings.Add(component);
                }

                // O XML do usuário substitui os elementos de mesmo nome; o restante do componente permanece.
                var nodes = ParseFragment(extra.Xml).Elements().ToList();
                foreach (var name in nodes.Select(n => n.Name).Distinct().ToList())
                    component.Elements(name).Remove();
                component.Add(nodes);
            }
        }

        // ---- Etapas ----

        private void AddAccountSteps()
        {
            if (Accounts.Mode == UnattendAccountMode.LocalAccounts && Accounts.AutoLogon != UnattendAutoLogonMode.None)
            {
                firstLogon.Add(@"Set-ItemProperty -LiteralPath 'Registry::HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name 'AutoLogonCount' -Type 'DWord' -Force -Value 0;");
                // Apaga as cópias do arquivo de resposta, que contêm senhas.
                firstLogon.Add(@"Remove-Item -LiteralPath 'C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\Setup\Scripts\Wifi.xml' -Force -ErrorAction 'SilentlyContinue' -Verbose;");
            }

            if (Accounts.PasswordExpiration == UnattendPasswordExpiration.Never)
                system.Add("net.exe accounts /maxpwage:UNLIMITED;");
            else if (Accounts.PasswordExpiration == UnattendPasswordExpiration.Days)
                system.Add(Invariant($"net.exe accounts /maxpwage:{Accounts.PasswordMaxAgeDays};"));

            if (Accounts.Lockout == UnattendLockoutMode.Disabled)
                system.Add("net.exe accounts /lockoutthreshold:0;");
            else if (Accounts.Lockout == UnattendLockoutMode.Custom)
                system.Add(Invariant($"net.exe accounts /lockoutthreshold:{Accounts.LockoutThreshold} /lockoutduration:{Accounts.LockoutDurationMinutes} /lockoutwindow:{Accounts.LockoutWindowMinutes};"));

            if (General.BypassNetworkRequirement)
                MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE", "BypassNRO", 1);

            if (Accounts.DisableCoreIsolation)
            {
                MachineRegistry(@"System\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", 0);
                MachineRegistry(@"System\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0);
            }
        }

        private void AddWifiSteps()
        {
            var wifi = Accounts.Wifi;
            XDocument profile;
            if (wifi.Mode == UnattendWifiMode.Configure)
                profile = WifiProfile(wifi);
            else if (wifi.Mode == UnattendWifiMode.ProfileXml)
                profile = ParseXml(wifi.ProfileXml);
            else
                return;

            XNamespace w = WifiNamespace;
            var path = Embed("Wifi.xml", profile.ToString());
            var name = profile.Root!.Element(w + "name")?.Value ?? wifi.Ssid;
            system.Add("""
                $deadline = [datetime]::Now.AddMinutes( 1 );
                while( ( Get-Service -Name 'WlanSvc' -ErrorAction 'SilentlyContinue' ).Status -ne 'Running' -and [datetime]::Now -lt $deadline ) {
                    Start-Sleep -Seconds 5;
                }
                """);
            system.Add($"netsh.exe wlan add profile filename=\"{path}\" user=all;");
            if (profile.Root.Element(w + "connectionMode")?.Value == "auto")
                system.Add($"netsh.exe wlan connect name={PsQuote(name)};");
        }

        private void AddBloatwareSteps()
        {
            var selected = UnattendAppCatalog.Bloatware
                .Where(app => plan.AppsAndScripts.RemovedApps.Contains(app.Id))
                .ToList();

            foreach (var app in selected.Where(a => a.Steps.Any(s => s.Kind == UnattendRemovalKind.Custom)))
                AddCustomRemoval(app.Id);

            AddRemover(selected, UnattendRemovalKind.Package, "Package",
                "Get-AppxProvisionedPackage -Online;",
                "$_.DisplayName -eq $selector;",
                "Remove-AppxProvisionedPackage -AllUsers -Online -ErrorAction 'Continue'");
            AddRemover(selected, UnattendRemovalKind.Capability, "Capability",
                "Get-WindowsCapability -Online | Where-Object -Property 'State' -NotIn -Value @('NotPresent'; 'Removed');",
                "($_.Name -split '~')[0] -eq $selector;",
                "Remove-WindowsCapability -Online -ErrorAction 'Continue'");
            AddRemover(selected, UnattendRemovalKind.OptionalFeature, "Feature",
                "Get-WindowsOptionalFeature -Online | Where-Object -Property 'State' -NotIn -Value @('Disabled'; 'DisabledWithPayloadRemoved');",
                "$_.FeatureName -eq $selector;",
                "Disable-WindowsOptionalFeature -Online -Remove -NoRestart -ErrorAction 'Continue'");
        }

        private void AddRemover(List<UnattendBloatware> apps, UnattendRemovalKind kind, string type, string get, string filter, string remove)
        {
            var selectors = apps.SelectMany(a => a.Steps).Where(s => s.Kind == kind).Select(s => $"\t{PsQuote(s.Selector)};").ToList();
            if (selectors.Count == 0)
                return;

            system.InvokeFile(Embed($"Remove{type}.ps1", $$"""
                $selectors = @(
                {{string.Join('\n', selectors)}}
                );
                $installed = & { {{get}} };
                foreach( $selector in $selectors ) {
                    $found = $installed | Where-Object -FilterScript { {{filter}} };
                    if( $found ) {
                        $found | ForEach-Object -Process { $_ | {{remove}}; };
                        "{{type}} '$selector' processed.";
                    } else {
                        "{{type}} '$selector' not installed.";
                    }
                }
                """));
        }

        private void AddCustomRemoval(string id)
        {
            const string oobeUpdates = @"Registry::HKLM\Software\Microsoft\WindowsUpdate\Orchestrator\UScheduler_Oobe";
            switch (id)
            {
                case "OneDrive":
                    system.Add("""
                        @(
                          'C:\Users\Default\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk';
                          'C:\Windows\System32\OneDriveSetup.exe';
                          'C:\Windows\SysWOW64\OneDriveSetup.exe';
                        ) | Where-Object -FilterScript { [System.IO.File]::Exists( $_ ); } | Remove-Item -Verbose -ErrorAction 'Continue';
                        """);
                    defaultUser.Add(@"Remove-ItemProperty -LiteralPath 'Registry::HKU\DefaultUser\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'OneDriveSetup' -Force -ErrorAction 'Continue';");
                    break;
                case "Teams":
                    MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Communications", "ConfigureChatAutoInstall", 0);
                    break;
                case "Notepad":
                    system.Add("""
                        reg.exe add "HKCR\.txt\ShellNew" /v ItemName /t REG_EXPAND_SZ /d "@C:\Windows\system32\notepad.exe,-470" /f;
                        reg.exe add "HKCR\.txt\ShellNew" /v NullFile /t REG_SZ /f;
                        reg.exe add "HKCR\txtfilelegacy" /v FriendlyTypeName /t REG_EXPAND_SZ /d "@C:\Windows\system32\notepad.exe,-469" /f;
                        reg.exe add "HKCR\txtfilelegacy" /ve /t REG_SZ /d "Text Document" /f;
                        """);
                    DefaultRegistry(@"Software\Microsoft\Notepad", "ShowStoreBanner", 0);
                    break;
                case "Outlook":
                    system.Add($@"Remove-Item -LiteralPath '{oobeUpdates}\OutlookUpdate' -Force -ErrorAction 'SilentlyContinue';");
                    break;
                case "DevHome":
                    system.Add($@"Remove-Item -LiteralPath '{oobeUpdates}\DevHomeUpdate' -Force -ErrorAction 'SilentlyContinue';");
                    break;
                case "Copilot":
                    userOnce.Add("Get-AppxPackage -Name 'Microsoft.Windows.Ai.Copilot.Provider' | Remove-AppxPackage;");
                    DefaultRegistry(@"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1);
                    break;
                case "XboxApps":
                    DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                    break;
                case "InternetExplorer":
                    defaultUser.Add("reg.exe add \"HKU\\DefaultUser\\Software\\Microsoft\\Internet Explorer\\LowRegistry\\Audio\\PolicyConfig\\PropertyStore\" /f;");
                    break;
            }
        }

        private void MachineRegistry(string key, string name, int value) =>
            system.Add(Invariant($"reg.exe add \"HKLM\\{key}\" /v \"{name}\" /t REG_DWORD /d {value} /f;"));

        private void DefaultRegistry(string key, string name, int value) =>
            defaultUser.Add(Invariant($"reg.exe add \"HKU\\DefaultUser\\{key}\" /v \"{name}\" /t REG_DWORD /d {value} /f;"));

        private void ScheduledTask(string name)
        {
            var path = EmbedResource($"{name}.xml");
            system.Add($"Register-ScheduledTask -TaskName '{name}' -Xml $( Get-Content -LiteralPath '{path}' -Raw );");
        }

        private void AddSystemSteps()
        {
            const string policies = @"SOFTWARE\Policies\Microsoft";
            foreach (var tweak in UnattendCatalogs.Tweaks.Where(t => plan.System.Tweaks.Contains(t.Id)))
            {
                switch (tweak.Id)
                {
                    case "DisableAppSuggestions":
                        defaultUser.Add("""
                            $names = @(
                              'ContentDeliveryAllowed'; 'FeatureManagementEnabled'; 'OEMPreInstalledAppsEnabled'; 'PreInstalledAppsEnabled';
                              'PreInstalledAppsEverEnabled'; 'SilentInstalledAppsEnabled'; 'SoftLandingEnabled'; 'SubscribedContentEnabled';
                              'SubscribedContent-310093Enabled'; 'SubscribedContent-338387Enabled'; 'SubscribedContent-338388Enabled';
                              'SubscribedContent-338389Enabled'; 'SubscribedContent-338393Enabled'; 'SubscribedContent-353694Enabled';
                              'SubscribedContent-353696Enabled'; 'SubscribedContent-353698Enabled'; 'SystemPaneSuggestionsEnabled';
                            );
                            foreach( $name in $names ) {
                              reg.exe add "HKU\DefaultUser\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager" /v $name /t REG_DWORD /d 0 /f;
                            }
                            """);
                        MachineRegistry($@"{policies}\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1);
                        break;
                    case "PreventDeviceEncryption":
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\BitLocker", "PreventDeviceEncryption", 1);
                        break;
                    case "AllowPowerShellScripts":
                        system.Add("Set-ExecutionPolicy -Scope 'LocalMachine' -ExecutionPolicy 'RemoteSigned' -Force;");
                        break;
                    case "EnableLongPaths":
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1);
                        break;
                    case "HideEdgeFirstRun":
                        MachineRegistry($@"{policies}\Edge", "HideFirstRunExperience", 1);
                        break;
                    case "MakeEdgeUninstallable":
                        system.InvokeFile(EmbedResource("MakeEdgeUninstallable.ps1"));
                        break;
                    case "PreventAutomaticReboot":
                        MachineRegistry($@"{policies}\Windows\WindowsUpdate\AU", "AUOptions", 4);
                        MachineRegistry($@"{policies}\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", 1);
                        ScheduledTask("MoveActiveHours");
                        break;
                    case "DisableFastStartup":
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0);
                        break;
                    case "EnableRemoteDesktop":
                        system.Add("netsh.exe advfirewall firewall set rule group=\"@FirewallAPI.dll,-28752\" new enable=Yes;");
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections", 0);
                        break;
                    case "HardenSystemDriveAcl":
                        system.Add("icacls.exe C:\\ /remove:g \"*S-1-5-11\";");
                        break;
                    case "DeleteJunctions":
                        firstLogon.Add("""
                            @(
                                Get-ChildItem -LiteralPath 'C:\' -Force;
                                Get-ChildItem -LiteralPath 'C:\Users' -Force;
                                Get-ChildItem -LiteralPath 'C:\Users\Default' -Force -Recurse -Depth 2;
                                Get-ChildItem -LiteralPath 'C:\Users\Public' -Force -Recurse -Depth 2;
                                Get-ChildItem -LiteralPath 'C:\ProgramData' -Force;
                            ) | Where-Object -FilterScript { $_.Attributes.HasFlag( [System.IO.FileAttributes]::ReparsePoint ); } | Remove-Item -Force -Recurse -Verbose;
                            """);
                        break;
                    case "DisableUac":
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", 0);
                        break;
                    case "DisableSmartScreen":
                        system.Add("reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\" /v SmartScreenEnabled /t REG_SZ /d \"Off\" /f;");
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WTDS\Components", "ServiceEnabled", 0);
                        DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation", 0);
                        break;
                    case "DisableSmartAppControl":
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", 0);
                        break;
                    case "DisableSystemRestore":
                        firstLogon.Add(@"Disable-ComputerRestore -Drive 'C:\';");
                        break;
                    case "TurnOffSystemSounds":
                        defaultUser.InvokeFile(EmbedResource("TurnOffSystemSounds.ps1"));
                        userOnce.Add(@"Set-ItemProperty -LiteralPath 'Registry::HKCU\AppEvents\Schemes' -Name '(Default)' -Type 'String' -Value '.None';");
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\BootAnimation", "DisableStartupSound", 1);
                        break;
                    case "DisableLastAccess":
                        system.Add("fsutil.exe behavior set disableLastAccess 1;");
                        break;
                    case "DisableEdgeStartupBoost":
                        MachineRegistry($@"{policies}\Edge\Recommended", "BackgroundModeEnabled", 0);
                        MachineRegistry($@"{policies}\Edge\Recommended", "StartupBoostEnabled", 0);
                        break;
                    case "DeleteEdgeDesktopIcon":
                        system.Add(@"Remove-Item -LiteralPath 'C:\Users\Public\Desktop\Microsoft Edge.lnk' -ErrorAction 'SilentlyContinue' -Verbose;");
                        userOnce.Add("Remove-Item -LiteralPath \"${env:USERPROFILE}\\Desktop\\Microsoft Edge.lnk\" -ErrorAction 'SilentlyContinue' -Verbose;");
                        break;
                    case "PauseWindowsUpdate":
                        ScheduledTask("PauseWindowsUpdate");
                        break;
                    case "DisablePointerPrecision":
                        defaultUser.Add("""
                            foreach( $name in 'MouseSpeed', 'MouseThreshold1', 'MouseThreshold2' ) {
                                Set-ItemProperty -LiteralPath 'Registry::HKU\DefaultUser\Control Panel\Mouse' -Name $name -Type 'String' -Value 0 -Force;
                            }
                            """);
                        break;
                    case "DeleteWindowsOld":
                        firstLogon.Add("cmd.exe /c \"rmdir C:\\Windows.old\";");
                        break;
                    case "DisableRestartSignOn":
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "DisableAutomaticRestartSignOn", 1);
                        break;
                    case "DisableWpbt":
                        MachineRegistry(@"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1);
                        break;
                    case "PreventDeviceApps":
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Metadata", "PreventDeviceMetadataFromNetwork", 1);
                        MachineRegistry(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Device Installer", "DisableCoInstallers", 1);
                        break;
                    case "HideInfoTips":
                        DefaultRegistry(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowInfoTip", 0);
                        break;
                }
            }
        }

        private void AddKeyboardSteps()
        {
            var s = plan.System;
            (UnattendLockKey Key, int Indicator, byte ScanCode)[] keys =
                [(s.CapsLock, 1, 0x3A), (s.NumLock, 2, 0x45), (s.ScrollLock, 4, 0x46)];

            if (keys.Any(k => k.Key != UnattendLockKey.Default))
            {
                var indicators = keys.Where(k => k.Key == UnattendLockKey.On).Sum(k => k.Indicator);
                defaultUser.Add(Invariant($$"""
                    foreach( $root in 'Registry::HKU\.DEFAULT', 'Registry::HKU\DefaultUser' ) {
                        Set-ItemProperty -LiteralPath "$root\Control Panel\Keyboard" -Name 'InitialKeyboardIndicators' -Type 'String' -Value {{indicators}} -Force;
                    }
                    """));
            }

            var ignored = keys.Where(k => k.Key == UnattendLockKey.Disabled).ToList();
            if (ignored.Count > 0)
            {
                using var map = new MemoryStream();
                map.Write(new byte[8]);
                map.Write(BitConverter.GetBytes(ignored.Count + 1));
                foreach (var key in ignored)
                    map.Write([0, 0, key.ScanCode, 0]);
                map.Write(new byte[4]);
                system.Add($@"Set-ItemProperty -LiteralPath 'Registry::HKLM\SYSTEM\CurrentControlSet\Control\Keyboard Layout' -Name 'Scancode Map' -Type 'Binary' -Value ([convert]::FromBase64String('{Convert.ToBase64String(map.ToArray())}'));");
            }

            if (s.StickyKeys != UnattendStickyKeys.Default)
            {
                // SKF_AVAILABLE | SKF_CONFIRMHOTKEY
                var flags = 0x2 | 0x8;
                if (s.StickyKeys == UnattendStickyKeys.Custom)
                {
                    foreach (var flag in s.StickyKeyFlags)
                    {
                        flags |= flag switch
                        {
                            "HotKeyActive" => 0x4,
                            "HotKeySound" => 0x10,
                            "Indicator" => 0x20,
                            "AudibleFeedback" => 0x40,
                            "TriState" => 0x80,
                            "TwoKeysOff" => 0x100,
                            _ => 0,
                        };
                    }
                }

                defaultUser.Add(Invariant($"reg.exe add \"HKU\\DefaultUser\\Control Panel\\Accessibility\\StickyKeys\" /v Flags /t REG_SZ /d {flags} /f;"));
                system.Add(Invariant($"reg.exe add \"HKU\\.DEFAULT\\Control Panel\\Accessibility\\StickyKeys\" /v Flags /t REG_SZ /d {flags} /f;"));
            }
        }

        private void AddAppearanceSteps()
        {
            var a = plan.Appearance;
            const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

            if (a.ShowFileExtensions)
                DefaultRegistry(advanced, "HideFileExt", 0);
            if (a.HiddenFiles != UnattendHiddenFiles.HideHiddenAndSystem)
                DefaultRegistry(advanced, "Hidden", 1);
            if (a.HiddenFiles == UnattendHiddenFiles.ShowHidden)
                DefaultRegistry(advanced, "ShowSuperHidden", 0);
            else if (a.HiddenFiles == UnattendHiddenFiles.ShowAll)
                DefaultRegistry(advanced, "ShowSuperHidden", 1);
            if (a.ClassicContextMenu)
            {
                userOnce.Add("reg.exe add \"HKCU\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32\" /ve /f;");
                userOnce.RestartExplorer = true;
            }

            if (a.LaunchToThisPc)
                userOnce.Add($@"Set-ItemProperty -LiteralPath 'Registry::HKCU\{advanced}' -Name 'LaunchTo' -Type 'DWord' -Value 1;");
            if (a.ShowEndTask)
                DefaultRegistry(advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1);
            if (a.TaskbarSearch != UnattendSearchMode.Box)
            {
                userOnce.Add(Invariant($@"Set-ItemProperty -LiteralPath 'Registry::HKCU\Software\Microsoft\Windows\CurrentVersion\Search' -Name 'SearchboxTaskbarMode' -Type 'DWord' -Value {(int)a.TaskbarSearch};"));
                userOnce.RestartExplorer = true;
            }

            if (a.TaskbarIcons == UnattendPinMode.RemoveAll)
                RemoveTaskbarPins();
            if (a.StartPins == UnattendPinMode.RemoveAll)
            {
                system.InvokeFile(Embed("SetStartPins.ps1", """
                    if( [System.Environment]::OSVersion.Version.Build -lt 20000 ) {
                        return;
                    }
                    $key = 'Registry::HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\Start';
                    New-Item -Path $key -ItemType 'Directory' -ErrorAction 'SilentlyContinue';
                    Set-ItemProperty -LiteralPath $key -Name 'ConfigureStartPins' -Value '{"pinnedList":[]}' -Type 'String';
                    """));
            }

            if (a.DisableWidgets)
                MachineRegistry(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0);
            if (a.HideTaskViewButton)
                DefaultRegistry(advanced, "ShowTaskViewButton", 0);
            if (a.LeftTaskbar)
                DefaultRegistry(advanced, "TaskbarAl", 0);
            if (a.DisableBingResults)
                DefaultRegistry(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1);

            if (a.Theme != UnattendTheme.Default)
            {
                var light = a.Theme == UnattendTheme.Light ? 1 : 0;
                foreach (var name in new[] { "SystemUsesLightTheme", "AppsUseLightTheme" })
                    userOnce.Add(Invariant($"reg.exe add \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" /v {name} /t REG_DWORD /d {light} /f;"));
                userOnce.RestartExplorer = true;
            }

            AddVisualEffects(a);

            if (a.CustomizeDesktopIcons)
            {
                foreach (var panel in new[] { "ClassicStartMenu", "NewStartPanel" })
                {
                    var key = $@"Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\{panel}";
                    userOnce.Add(string.Join('\n', UnattendAppCatalog.DesktopIcons
                        .Select(icon => Invariant($"Set-ItemProperty -Path '{key}' -Name '{icon.Clsid}' -Value {(a.DesktopIcons.Contains(icon.Id) ? 0 : 1)} -Type 'DWord';"))
                        .Prepend($"New-Item -Path '{key}' -Force;")));
                }

                userOnce.RestartExplorer = true;
            }

            if (a.CustomizeStartFolders)
            {
                var bytes = UnattendAppCatalog.StartFolders
                    .Where(f => a.StartFolders.Contains(f.Id))
                    .SelectMany(f => Convert.FromBase64String(f.Bytes))
                    .ToArray();
                userOnce.Add($@"Set-ItemProperty -Path 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Start' -Name 'VisiblePlaces' -Value $( [convert]::FromBase64String('{Convert.ToBase64String(bytes)}') ) -Type 'Binary';");
            }
        }

        private void RemoveTaskbarPins()
        {
            var layout = Embed("TaskbarLayoutModification.xml", """
                <LayoutModificationTemplate xmlns="http://schemas.microsoft.com/Start/2014/LayoutModification" xmlns:defaultlayout="http://schemas.microsoft.com/Start/2014/FullDefaultLayout" xmlns:taskbar="http://schemas.microsoft.com/Start/2014/TaskbarLayout" Version="1">
                  <CustomTaskbarLayoutCollection PinListPlacement="Replace">
                    <defaultlayout:TaskbarLayout>
                      <taskbar:TaskbarPinList>
                        <taskbar:DesktopApp DesktopApplicationLinkPath="#leaveempty" />
                      </taskbar:TaskbarPinList>
                    </defaultlayout:TaskbarLayout>
                  </CustomTaskbarLayoutCollection>
                </LayoutModificationTemplate>
                """);
            MachineRegistry(@"Software\Policies\Microsoft\Windows\CloudContent", "DisableCloudOptimizedContent", 1);
            system.Add("[System.Diagnostics.EventLog]::CreateEventSource( 'WinProvision', 'Application' );");
            defaultUser.Add($"reg.exe add \"HKU\\DefaultUser\\Software\\Policies\\Microsoft\\Windows\\Explorer\" /v \"StartLayoutFile\" /t REG_SZ /d \"{layout}\" /f;");
            DefaultRegistry(@"Software\Policies\Microsoft\Windows\Explorer", "LockedStartLayout", 1);
            EmbedResource("UnlockStartLayout.vbs");
            ScheduledTask("UnlockStartLayout");
            userOnce.Add("[System.Diagnostics.EventLog]::WriteEntry( 'WinProvision', \"User '$env:USERNAME' has requested to unlock the Start menu layout.\", [System.Diagnostics.EventLogEntryType]::Information, 1 );");
        }

        private void AddVisualEffects(UnattendAppearanceSection a)
        {
            if (a.VisualEffects == UnattendVisualEffects.Default)
                return;

            var setting = a.VisualEffects switch
            {
                UnattendVisualEffects.BestAppearance => 1,
                UnattendVisualEffects.BestPerformance => 2,
                _ => 3,
            };
            system.Add(string.Join('\n', UnattendCatalogs.VisualEffects.Select(effect =>
            {
                var on = setting == 1 || (setting == 3 && a.CustomEffects.Contains(effect));
                return Invariant($"Set-ItemProperty -LiteralPath \"Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\VisualEffects\\{effect}\" -Name 'DefaultValue' -Value {(on ? 1 : 0)} -Type 'DWord' -Force;");
            })));
            userOnce.Add(Invariant($@"Set-ItemProperty -LiteralPath 'Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects' -Name 'VisualFXSetting' -Type 'DWord' -Value {setting} -Force;"));
        }

        private void AddGuestTools()
        {
            void Install(string name, string file, string arguments, string missing) => firstLogon.InvokeFile(Embed(name, $$"""
                foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                    $exe = "${letter}:\{{file}}";
                    if( Test-Path -LiteralPath $exe ) {
                        Start-Process -FilePath $exe -ArgumentList {{arguments}} -Wait;
                        return;
                    }
                }
                '{{missing}}';
                """));

            if (Accounts.VirtualBoxGuestAdditions)
            {
                firstLogon.InvokeFile(Embed("VBoxGuestAdditions.ps1", """
                    foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                        $exe = "${letter}:\VBoxWindowsAdditions.exe";
                        if( Test-Path -LiteralPath $exe ) {
                            $certs = "${letter}:\cert";
                            Start-Process -FilePath "${certs}\VBoxCertUtil.exe" -ArgumentList "add-trusted-publisher ${certs}\vbox*.cer", "--root ${certs}\vbox*.cer" -Wait;
                            Start-Process -FilePath $exe -ArgumentList '/with_wddm', '/S' -Wait;
                            return;
                        }
                    }
                    'VBoxGuestAdditions.iso is not attached to this VM.';
                    """));
            }

            if (Accounts.VmwareTools)
            {
                firstLogon.InvokeFile(Embed("VMwareTools.ps1", """
                    foreach( $letter in 'DEFGHIJKLMNOPQRSTUVWXYZ'.ToCharArray() ) {
                        $exe = "${letter}:\setup.exe";
                        if( ( Get-Item -LiteralPath $exe -ErrorAction 'SilentlyContinue' ).VersionInfo.ProductName -eq 'VMware Tools' ) {
                            Start-Process -FilePath $exe -ArgumentList '/s /v /qn REBOOT=R' -Wait;
                            return;
                        }
                    }
                    'VMware Tools image (windows.iso) is not attached to this VM.';
                    """));
            }

            if (Accounts.VirtIoGuestTools)
                Install("VirtIoGuestTools.ps1", "virtio-win-guest-tools.exe", "'/passive', '/norestart'", "VirtIO Guest Tools image is not attached to this VM.");
            if (Accounts.ParallelsTools)
                Install("ParallelsTools.ps1", "PTAgent.exe", "'/install_silent'", "Parallels Tools image is not attached to this VM.");
        }

        private void AddUserScripts()
        {
            var apps = plan.AppsAndScripts;
            if (apps.RestartExplorer)
                userOnce.RestartExplorer = true;

            if (apps.AppLockerPolicyXml.Trim().Length > 0)
            {
                var path = Embed("AppLockerPolicy.xml", ParseXml(apps.AppLockerPolicyXml).ToString());
                system.Add($"""
                    Get-Service -Name 'AppIDSvc' | Set-Service -StartupType 'Automatic';
                    Get-Service -Name 'AppIDSvc' | Start-Service;
                    Set-AppLockerPolicy -XmlPolicy '{path}';
                    """);
            }

            var index = 0;
            foreach (var script in apps.Scripts)
            {
                var extension = script.Type == UnattendScriptType.Ps1 ? "ps1" : "cmd";
                var path = Embed(Invariant($"unattend-{++index:x2}.{extension}"), script.Content);
                var sequence = script.Stage switch
                {
                    UnattendScriptStage.System => system,
                    UnattendScriptStage.DefaultUser => defaultUser,
                    UnattendScriptStage.FirstLogon => firstLogon,
                    _ => userOnce,
                };
                if (script.Type == UnattendScriptType.Ps1)
                    sequence.InvokeFile(path);
                else
                    sequence.Add(path + ";");
            }
        }
    }

    // Extrai os arquivos embutidos; .cmd e .vbs precisam de CRLF, que o parser XML normaliza para LF.
    private const string ExtractScript = """
        param( [xml] $Document );
        foreach( $file in $Document.unattend.Extensions.File ) {
            $path = [System.Environment]::ExpandEnvironmentVariables( $file.GetAttribute( 'path' ) );
            $null = New-Item -ItemType 'Directory' -Force -Path ( Split-Path -Path $path -Parent );
            $encoding = switch( [System.IO.Path]::GetExtension( $path ) ) {
                { $_ -in '.ps1', '.xml' } { [System.Text.UTF8Encoding]::new( $true ); }
                { $_ -in '.reg', '.vbs', '.js' } { [System.Text.UnicodeEncoding]::new( $false, $true ); }
                default { [System.Text.Encoding]::Default; }
            };
            $text = $file.InnerText.Trim() -replace '\r?\n', "`r`n";
            $bytes = $encoding.GetPreamble() + $encoding.GetBytes( $text );
            [System.IO.File]::WriteAllBytes( $path, $bytes );
        }
        """;
}
