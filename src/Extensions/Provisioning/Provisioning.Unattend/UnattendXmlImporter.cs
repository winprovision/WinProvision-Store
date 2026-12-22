using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

public sealed record UnattendImportResult(UnattendPlan Plan, IReadOnlyList<UnattendIssue> Warnings);

/// <summary>
/// XML → plano. Arquivos gerados aqui voltam completos; arquivos de outras origens (ou editados à mão)
/// são lidos pelos elementos padrão, com avisos. DTD e entidades externas são recusadas (XXE).
/// </summary>
public static class UnattendXmlImporter
{
    public const long MaximumBytes = 5_000_000;

    private static readonly XNamespace Ns = UnattendXmlBuilder.Ns;
    private static readonly XNamespace Ext = UnattendXmlBuilder.Extensions;

    private static readonly string[] LabConfigChecks =
        ["BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck", "BypassCPUCheck", "BypassStorageCheck"];

    public static UnattendImportResult ImportFile(string path) => Import(ReadFile(path));

    public static string ReadFile(string path)
    {
        var info = new FileInfo(path);
        return info.Length <= MaximumBytes
            ? File.ReadAllText(path)
            : throw new UnattendException("The XML file is too large.");
    }

    public static UnattendImportResult Import(string xml)
    {
        XDocument document;
        try
        {
            document = UnattendXmlBuilder.ParseXml(xml);
        }
        catch (XmlException exception)
        {
            throw new UnattendException($"The file is not valid XML: {exception.Message}");
        }

        var root = document.Root!;
        if (root.Name != Ns + "unattend")
            throw new UnattendException("The file is not a Windows answer file (unattend).");

        var warnings = new List<UnattendIssue>();
        var (stored, intact) = ReadStored(document);
        var plan = stored ?? Foreign(root, warnings);

        if (stored is not null && !intact)
        {
            warnings.Add(new("import.edited", "The file was edited by hand. Changes outside the standard settings were not imported."));
            plan = ApplyStandard(plan, root);
        }

        return new(RestoreSecrets(plan, root), warnings);
    }

    private static (UnattendPlan? Plan, bool Intact) ReadStored(XDocument document)
    {
        var copy = new XDocument(document);
        var element = copy.Root!.Element(Ext + "Extensions")?.Element(Ext + UnattendPlanStore.ElementName);
        if (element is null)
            return (null, false);

        element.Remove();
        try
        {
            var plan = UnattendPlanStore.FromJson(element.Value);
            copy.Declaration ??= new XDeclaration("1.0", "utf-8", null);
            return (plan, string.Equals((string?)element.Attribute("sha256"), UnattendPlanStore.Hash(copy), StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return (null, false);
        }
    }

    private static UnattendPlan Foreign(XElement root, List<UnattendIssue> warnings)
    {
        warnings.Add(new("import.foreign", "The file was not created by WinProvision. Only the standard settings were imported; review every tab."));
        if (root.Descendants(Ns + "DiskConfiguration").Any() || root.Descendants(Ns + "RunSynchronousCommand").Any() || root.Descendants(Ns + "SynchronousCommand").Any())
            warnings.Add(new("import.commands", "Disk settings and custom commands in this file were not imported."));
        return ApplyStandard(new UnattendPlan
        {
            General = new() { DisplayLanguage = "", Keyboards = [], TimeZone = "", Edition = UnattendCatalogs.InteractiveEdition },
            System = new() { ExpressSettings = UnattendExpressSettings.Interactive },
            // As opções de disco de um arquivo externo não são importadas: nada de particionar por conta própria.
            DiskAndPe = new() { PeMode = UnattendPeMode.Interactive },
        }, root);
    }

    private static XElement? Component(XElement root, string pass, string name) => root
        .Elements(Ns + "settings").Where(s => (string?)s.Attribute("pass") == pass)
        .Elements(Ns + "component").FirstOrDefault(c => (string?)c.Attribute("name") == name);

    private static UnattendPlan ApplyStandard(UnattendPlan plan, XElement root)
    {
        var general = plan.General;
        var disk = plan.DiskAndPe;
        var accounts = plan.AccountsAndNetwork;
        var system = plan.System;

        var pnp = Component(root, "windowsPE", "Microsoft-Windows-PnpCustomizationsWinPE");
        var driverPaths = pnp?.Elements(Ns + "DriverPaths")
            .Elements(Ns + "PathAndCredentials")
            .Select(p => p.Element(Ns + "Path")?.Value?.Trim() ?? "")
            .Where(p => p.Length > 0)
            .ToList();
        if (driverPaths is { Count: > 0 })
            disk = disk with { DriverPaths = driverPaths };

        var architecture = (string?)root.Descendants(Ns + "component").FirstOrDefault()?.Attribute("processorArchitecture");
        if (Enum.TryParse<UnattendArchitecture>(architecture, ignoreCase: true, out var parsed))
            general = general with { Architecture = parsed };

        var international = Component(root, "oobeSystem", "Microsoft-Windows-International-Core");
        var internationalPe = Component(root, "windowsPE", "Microsoft-Windows-International-Core-WinPE");
        string? Locale(string name) => new[] { international, internationalPe }
            .Select(c => c?.Element(Ns + name)?.Value)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        if (Locale("UILanguage") is { } language)
            general = general with { DisplayLanguage = language };
        if (Locale("InputLocale") is { } locales)
            general = general with { Keyboards = locales.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) };

        var specialize = Component(root, "specialize", "Microsoft-Windows-Shell-Setup");
        if (specialize?.Element(Ns + "TimeZone")?.Value is { Length: > 0 } timeZone)
            general = general with { TimeZone = timeZone };
        if (specialize?.Element(Ns + "ComputerName")?.Value is { Length: > 0 } computer && computer != "*")
            general = general with { ComputerName = computer };

        var setup = Component(root, "windowsPE", "Microsoft-Windows-Setup");
        if (setup?.Element(Ns + "UseConfigurationSet")?.Value is { } configurationSet)
            general = general with { UseDistributionShare = string.Equals(configurationSet.Trim(), "true", StringComparison.OrdinalIgnoreCase) };
        var key = setup?.Element(Ns + "UserData")?.Element(Ns + "ProductKey")?.Element(Ns + "Key")?.Value
            ?? specialize?.Element(Ns + "ProductKey")?.Value;
        if (key is not null)
        {
            var edition = UnattendCatalogs.Editions.FirstOrDefault(e => e.GenericKey.Length > 0 && string.Equals(e.GenericKey, key, StringComparison.OrdinalIgnoreCase));
            general = edition is not null
                ? general with { Edition = edition.Id, ProductKey = "" }
                : key.StartsWith("00000-", StringComparison.Ordinal)
                    ? general with { Edition = UnattendCatalogs.InteractiveEdition }
                    : general with { ProductKey = key };
        }

        var commands = root.Descendants(Ns + "Path").Select(p => p.Value).ToList();
        if (commands.Any(c => LabConfigChecks.Any(check => c.Contains(check, StringComparison.OrdinalIgnoreCase))))
            general = general with { BypassWindows11Requirements = true };
        if (commands.Any(c => c.Contains("BypassNRO", StringComparison.OrdinalIgnoreCase)))
            general = general with { BypassNetworkRequirement = true };

        var shell = Component(root, "oobeSystem", "Microsoft-Windows-Shell-Setup");
        var oobe = shell?.Element(Ns + "OOBE");
        if (oobe?.Element(Ns + "ProtectYourPC")?.Value is { } protect)
            system = system with { ExpressSettings = protect == "3" ? UnattendExpressSettings.DisableAll : UnattendExpressSettings.EnableAll };
        if (oobe?.Element(Ns + "HideWirelessSetupInOOBE")?.Value == "true" && accounts.Wifi.Mode == UnattendWifiMode.Interactive)
            accounts = accounts with { Wifi = accounts.Wifi with { Mode = UnattendWifiMode.Skip } };
        if (oobe?.Element(Ns + "HideOnlineAccountScreens")?.Value == "true" && accounts.Mode == UnattendAccountMode.InteractiveMicrosoft)
            accounts = accounts with { Mode = UnattendAccountMode.InteractiveLocal };

        var userAccounts = shell?.Element(Ns + "UserAccounts");
        if (userAccounts is not null)
        {
            var autoLogon = shell!.Element(Ns + "AutoLogon");
            accounts = accounts with
            {
                Mode = UnattendAccountMode.LocalAccounts,
                Accounts = [.. userAccounts.Elements(Ns + "LocalAccounts").Elements(Ns + "LocalAccount").Select(a => new UnattendAccount
                {
                    Name = a.Element(Ns + "Name")?.Value ?? "",
                    DisplayName = a.Element(Ns + "DisplayName")?.Value ?? "",
                    Administrator = (a.Element(Ns + "Group")?.Value ?? "").Contains("Administrators", StringComparison.OrdinalIgnoreCase),
                })],
                AutoLogon = autoLogon?.Element(Ns + "Enabled")?.Value != "true"
                    ? UnattendAutoLogonMode.None
                    : string.Equals(autoLogon.Element(Ns + "Username")?.Value, "Administrator", StringComparison.OrdinalIgnoreCase)
                        ? UnattendAutoLogonMode.BuiltinAdministrator
                        : UnattendAutoLogonMode.FirstAdministrator,
            };
        }

        return plan with { General = general, DiskAndPe = disk, AccountsAndNetwork = accounts, System = system };
    }

    private static UnattendPlan RestoreSecrets(UnattendPlan plan, XElement root)
    {
        var accounts = plan.AccountsAndNetwork;
        var userAccounts = Component(root, "oobeSystem", "Microsoft-Windows-Shell-Setup")?.Element(Ns + "UserAccounts");
        var local = userAccounts?.Elements(Ns + "LocalAccounts").Elements(Ns + "LocalAccount").ToList() ?? [];

        var wifiFile = root.Element(Ext + "Extensions")?.Elements(Ext + "File")
            .FirstOrDefault(f => ((string?)f.Attribute("path") ?? "").EndsWith(@"\Wifi.xml", StringComparison.OrdinalIgnoreCase));
        var wifi = accounts.Wifi;
        if (wifiFile is not null && wifi.Mode == UnattendWifiMode.ProfileXml)
        {
            wifi = wifi with { ProfileXml = wifiFile.Value };
        }
        else if (wifiFile is not null && wifi.Mode == UnattendWifiMode.Configure)
        {
            XNamespace w = UnattendXmlBuilder.WifiNamespace;
            try
            {
                wifi = wifi with { Password = UnattendXmlBuilder.ParseXml(wifiFile.Value).Descendants(w + "keyMaterial").FirstOrDefault()?.Value ?? "" };
            }
            catch (XmlException)
            {
                // Perfil editado e inválido: a senha fica em branco e o validador avisa.
            }
        }

        // specialize vem primeiro: em windowsPE a chave pode ser a genérica da edição.
        var productKey = new[]
        {
            Component(root, "specialize", "Microsoft-Windows-Shell-Setup")?.Element(Ns + "ProductKey")?.Value,
            Component(root, "windowsPE", "Microsoft-Windows-Setup")?.Element(Ns + "UserData")?.Element(Ns + "ProductKey")?.Element(Ns + "Key")?.Value,
        }.FirstOrDefault(IsUserProductKey);

        return plan with
        {
            General = productKey is null ? plan.General : plan.General with { ProductKey = productKey },
            AccountsAndNetwork = accounts with
            {
                Wifi = wifi,
                BuiltinAdministratorPassword = Password(userAccounts?.Element(Ns + UnattendPasswordEncoder.AdministratorPasswordSuffix), UnattendPasswordEncoder.AdministratorPasswordSuffix),
                Accounts = [.. accounts.Accounts.Select(account => account with
                {
                    Password = Password(
                        local.FirstOrDefault(e => e.Element(Ns + "Name")?.Value == account.Name)?.Element(Ns + "Password"),
                        UnattendPasswordEncoder.PasswordSuffix),
                })],
            },
        };
    }

    private static bool IsUserProductKey(string? key) =>
        !string.IsNullOrEmpty(key)
        && !key.StartsWith("00000-", StringComparison.Ordinal)
        && !UnattendCatalogs.Editions.Any(e => string.Equals(e.GenericKey, key, StringComparison.OrdinalIgnoreCase));

    private static string Password(XElement? element, string suffix)
    {
        var value = element?.Element(Ns + "Value")?.Value ?? "";
        return element?.Element(Ns + "PlainText")?.Value == "false"
            ? UnattendPasswordEncoder.Decode(value, suffix) ?? ""
            : value;
    }
}
