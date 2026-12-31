using System.Xml;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

public static partial class UnattendValidator
{
    private const int MaximumRunPath = 259;
    private const int MaximumCommandLine = 1024;

    /// <summary>Limite de leitura de um arquivo de resposta ou de um plano.</summary>
    public const long MaximumBytes = 5_000_000;

    public static string ReadFile(string path) => new FileInfo(path).Length <= MaximumBytes
        ? File.ReadAllText(path)
        : throw new UnattendException("The XML file is too large.");

    /// <summary>Confere a estrutura de um arquivo de resposta pronto, gerado aqui ou não.</summary>
    public static UnattendValidationResult ValidateXml(string xml)
    {
        var errors = new List<UnattendIssue>();
        var warnings = new List<UnattendIssue>();
        XDocument document;
        try
        {
            document = UnattendXmlBuilder.ParseXml(xml);
        }
        catch (XmlException exception)
        {
            return new([UnattendIssue.Format("xml.malformed", "The file is not valid XML: {0}", exception.Message)], []);
        }

        var ns = UnattendXmlBuilder.Ns;
        var root = document.Root!;
        if (root.Name != ns + "unattend")
            return new([new("xml.root", "The file is not a Windows answer file (unattend).")], []);

        foreach (var settings in root.Elements(ns + "settings"))
        {
            var pass = (string?)settings.Attribute("pass") ?? "";
            if (!UnattendCatalogs.ComponentPasses.Contains(pass))
                errors.Add(UnattendIssue.Format("xml.pass", "Unknown configuration pass: '{0}'.", pass));
        }

        foreach (var duplicate in root.Elements(ns + "settings").GroupBy(s => (string?)s.Attribute("pass")).Where(g => g.Count() > 1))
            errors.Add(UnattendIssue.Format("xml.pass", "The configuration pass '{0}' appears more than once.", duplicate.Key ?? ""));

        foreach (var component in root.Descendants(ns + "component"))
        {
            var architecture = (string?)component.Attribute("processorArchitecture");
            if (component.Attribute("name") is null || architecture is not ("amd64" or "x86" or "arm64" or "wow64"))
                errors.Add(new("xml.component", "A component is missing its name or has an invalid processorArchitecture."));
        }

        foreach (var list in root.Descendants().Where(e => e.Name == ns + "RunSynchronous" || e.Name == ns + "FirstLogonCommands"))
        {
            var orders = list.Elements().Select(c => c.Element(ns + "Order")?.Value).ToList();
            if (orders.Any(o => !int.TryParse(o, out _)) || orders.Distinct().Count() != orders.Count)
                errors.Add(new("xml.order", "Every command needs a unique numeric Order."));
        }

        if (root.Descendants(ns + "Path").Any(p => p.Parent?.Name == ns + "RunSynchronousCommand" && p.Value.Length > MaximumRunPath))
            errors.Add(UnattendIssue.Format("xml.commandLength", "A RunSynchronous command is longer than {0} characters.", $"{MaximumRunPath}"));
        if (root.Descendants(ns + "CommandLine").Any(c => c.Value.Length > MaximumCommandLine))
            errors.Add(UnattendIssue.Format("xml.commandLength", "A first logon command is longer than {0} characters.", $"{MaximumCommandLine}"));

        foreach (var secret in root.Descendants().Where(e => e.Name == ns + "Password" || e.Name == ns + "AdministratorPassword"))
        {
            var suffix = secret.Name.LocalName == "AdministratorPassword" ? UnattendPasswordEncoder.AdministratorPasswordSuffix : UnattendPasswordEncoder.PasswordSuffix;
            if (secret.Element(ns + "PlainText")?.Value == "false"
                && UnattendPasswordEncoder.Decode(secret.Element(ns + "Value")?.Value ?? "", suffix) is null)
            {
                errors.Add(new("xml.password", "A password is not encoded the way Windows expects."));
            }
            else if (secret.Element(ns + "PlainText")?.Value == "true" && secret.Element(ns + "Value")?.Value.Length > 0)
            {
                warnings.Add(new("accounts.plainText", "Passwords are stored in plain text."));
            }
        }

        var accounts = root.Descendants(ns + "LocalAccounts").Elements(ns + "LocalAccount").ToList();
        foreach (var duplicate in accounts
            .GroupBy(a => a.Element(ns + "Name")?.Value.Trim() ?? "", StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Count() > 1))
        {
            warnings.Add(UnattendIssue.Format("accounts.duplicate", "The local account '{0}' is declared more than once.", duplicate.Key));
        }

        if (accounts.Count > 0
            && !accounts.Any(a => a.Element(ns + "Group")?.Value.Contains("Administrators", StringComparison.OrdinalIgnoreCase) == true))
        {
            warnings.Add(new("accounts.noAdministrator", "None of the local accounts belongs to the Administrators group."));
        }

        return new(errors, warnings.Distinct().ToList());
    }
}
