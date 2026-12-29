// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static WinProvision.Providers.Provisioning.Unattend.UnattendBuildContext;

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

    /// <summary>Valida e gera. Plano inválido lança <see cref="UnattendException"/>.</summary>
    public static string Build(UnattendPlan plan)
    {
        var validation = UnattendValidator.Validate(plan);
        return validation.IsValid
            ? Serialize(BuildDocument(plan))
            : throw new UnattendException(string.Join(Environment.NewLine, validation.Errors.Select(e => e.Message)));
    }

    /// <summary>UTF-8 sem BOM, com CRLF.</summary>
    public static byte[] BuildBytes(UnattendPlan plan) => BuildBytes(plan, winPeOptions: null);

    /// <summary>UTF-8 sem BOM, com CRLF, permitindo opções internas de <c>windowsPE</c>.</summary>
    internal static byte[] BuildBytes(UnattendPlan plan, UnattendWinPeBuildOptions? winPeOptions)
    {
        var validation = UnattendValidator.Validate(plan);
        return validation.IsValid
            ? new UTF8Encoding(false).GetBytes(Serialize(BuildDocument(plan, winPeOptions)))
            : throw new UnattendException(string.Join(Environment.NewLine, validation.Errors.Select(e => e.Message)));
    }

    internal static string Serialize(XDocument document)
    {
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\r\n" };
        using (var writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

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

    internal static string PsQuote(string value)
    {
        // O PowerShell também trata as aspas tipográficas como aspas simples: todas são dobradas.
        foreach (var quote in (ReadOnlySpan<char>)['\'', '\u2018', '\u2019', '\u201A', '\u201B'])
            value = value.Replace($"{quote}", $"{quote}{quote}", StringComparison.Ordinal);
        return $"'{value}'";
    }

    internal static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    internal static XDocument BuildDocument(UnattendPlan plan, UnattendWinPeBuildOptions? winPeOptions = null)
    {
        var c = new UnattendBuildContext(plan);

        // A ordem das chamadas define a ordem dos passos e dos arquivos embutidos.
        UnattendAccountsBuilder.AddSteps(c);
        UnattendWifiBuilder.AddSteps(c);
        UnattendBloatwareBuilder.AddSteps(c);
        UnattendSystemTweaksBuilder.AddSystemSteps(c);
        UnattendSystemTweaksBuilder.AddKeyboardSteps(c);
        UnattendMachineSettingsBuilder.AddSteps(c);
        UnattendUserResourcesBuilder.AddSteps(c);
        UnattendAppearanceBuilder.AddSteps(c);
        UnattendGuestToolsBuilder.AddSteps(c);
        UnattendScriptsBuilder.AddSteps(c);

        var windowsPe = UnattendWinPeBuilder.Build(plan, c.Component, winPeOptions).ToList();
        var deploymentCommands = BuildSpecializeCommands(c);
        var firstLogonCommands = BuildFirstLogonCommands(c);

        var root = new XElement(Ns + "unattend",
            new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName),
            Pass("windowsPE", windowsPe),
            Pass("specialize", BuildSpecialize(c, deploymentCommands)),
            Pass("oobeSystem", UnattendAccountsBuilder.BuildOobe(c, firstLogonCommands)));

        AddExtraComponents(c, root);

        // O plano vai junto (sem senhas) para que a importação devolva todas as opções.
        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var extensions = new XElement(Extensions + "Extensions",
            c.Files.Count > 0 ? new XElement(Extensions + "ExtractScript", UnattendScriptsBuilder.ExtractScript) : null,
            c.Files);
        root.Add(extensions);
        var stored = UnattendPlanStore.ToElement(plan, UnattendPlanStore.Hash(document));
        extensions.Add(stored);
        return document;
    }

    private static XElement? Pass(string pass, IEnumerable<XElement?> components)
    {
        var list = components.OfType<XElement>().ToList();
        return list.Count == 0 ? null : new XElement(Ns + "settings", new XAttribute("pass", pass), list);
    }

    private static List<string> BuildSpecializeCommands(UnattendBuildContext c)
    {
        if (!c.UserOnce.IsEmpty)
        {
            var path = c.Embed(c.UserOnce.FileName, c.UserOnce.Build());
            var command = c.InvokeScript(path).Replace("\"", "\\\"\"", StringComparison.Ordinal);
            c.DefaultUser.Add($"reg.exe add \"HKU\\DefaultUser\\Software\\Microsoft\\Windows\\CurrentVersion\\RunOnce\" /v \"UnattendedSetup\" /t REG_SZ /d \"{command}\" /f;");
        }

        var defaultUserPath = c.DefaultUser.IsEmpty ? null : c.Embed(c.DefaultUser.FileName, c.DefaultUser.Build());
        var systemPath = c.System.IsEmpty ? null : c.Embed(c.System.FileName, c.System.Build());

        var commands = new List<string>();
        if (systemPath is not null)
            commands.Add(c.InvokeScript(systemPath));
        if (defaultUserPath is not null)
        {
            commands.Add("reg.exe load \"HKU\\DefaultUser\" \"C:\\Users\\Default\\NTUSER.DAT\"");
            commands.Add(c.InvokeScript(defaultUserPath));
            commands.Add("reg.exe unload \"HKU\\DefaultUser\"");
        }

        return commands;
    }

    private static List<string> BuildFirstLogonCommands(UnattendBuildContext c) =>
        c.FirstLogon.IsEmpty ? [] : [c.InvokeScript(c.Embed(c.FirstLogon.FileName, c.FirstLogon.Build()))];

    private static IEnumerable<XElement?> BuildSpecialize(UnattendBuildContext c, List<string> commands)
    {
        // Os arquivos embutidos são extraídos antes de qualquer comando que os use.
        if (c.Files.Count > 0)
        {
            commands.Insert(0, $"powershell.exe -WindowStyle \"{c.WindowStyle}\" -NoProfile -Command \"$xml = [xml]::new(); $xml.Load('C:\\Windows\\Panther\\unattend.xml'); $sb = [scriptblock]::Create($xml.unattend.Extensions.ExtractScript); Invoke-Command $sb -ArgumentList $xml;\"");
        }

        var shell = new List<XElement>();
        if (c.General.ComputerName.Length > 0)
            shell.Add(E("ComputerName", c.General.ComputerName));
        if (c.General.ProductKey.Length > 0)
            shell.Add(E("ProductKey", c.General.ProductKey.ToUpperInvariant()));
        if (c.General.TimeZone.Length > 0)
            shell.Add(E("TimeZone", c.General.TimeZone));

        return
        [
            commands.Count == 0 ? null : c.Component("Microsoft-Windows-Deployment",
                Commands("RunSynchronous", "RunSynchronousCommand", "Path", commands)),
            shell.Count == 0 ? null : c.Component("Microsoft-Windows-Shell-Setup", shell),
        ];
    }

    private static void AddExtraComponents(UnattendBuildContext c, XElement root)
    {
        var order = UnattendCatalogs.ComponentPasses.ToList();
        foreach (var extra in c.Plan.AppsAndScripts.ExtraComponents)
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

            var component = settings.Elements(Ns + "component").FirstOrDefault(e => (string?)e.Attribute("name") == extra.Name);
            if (component is null)
            {
                component = c.Component(extra.Name);
                settings.Add(component);
            }

            // O XML do usuário substitui os elementos de mesmo nome; o restante do componente permanece.
            var nodes = ParseFragment(extra.Xml).Elements().ToList();
            foreach (var name in nodes.Select(n => n.Name).Distinct().ToList())
                component.Elements(name).Remove();
            component.Add(nodes);
        }
    }
}
