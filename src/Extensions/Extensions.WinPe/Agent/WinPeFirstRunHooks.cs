using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.WinPe;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Liga os scripts de <c>C:\WinProvision\FirstRun</c> ao Windows recém-aplicado por dois gatilhos documentados pela
/// Microsoft: <c>SetupComplete.cmd</c>, antes da tela de logon, e <c>FirstLogonCommands</c>. O segundo existe porque o
/// Windows ignora o <c>SetupComplete.cmd</c> com chave OEM (exceto Enterprise); os scripts não repetem o que já foi feito.
/// Sem arquivo de resposta, é criado um que só tem esse comando, então o OOBE continua fazendo todas as perguntas.
/// </summary>
internal static class WinPeFirstRunHooks
{
    internal const string OriginalSetupComplete = "SetupComplete.original.cmd";

    private const string Component = "Microsoft-Windows-Shell-Setup";
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    // O Windows aplicado sempre inicia como C:, qualquer que seja a letra dele no WinPE.
    private const string InstalledFolder = @"C:\WinProvision\" + WinPeFirstRun.FolderName;

    public static async Task InstallAsync(
        IWinPePartitionFileSystem fileSystem,
        string windowsRoot,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var scripts = Path.Combine(windowsRoot, WinPeConfigLoader.WinProvisionFolderName, WinPeFirstRun.FolderName);
        try
        {
            if (fileSystem.FileExists(Path.Combine(scripts, WinPeFirstRun.SetupCompleteScript)))
                await HookSetupCompleteAsync(fileSystem, windowsRoot, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Aviso: o SetupComplete.cmd não pôde ser preparado; o WinProvision será instalado no primeiro logon: {ex.Message}");
        }

        try
        {
            if (fileSystem.FileExists(Path.Combine(scripts, WinPeFirstRun.FirstLogonScript)))
                HookFirstLogon(fileSystem, windowsRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            warnings.Add($"Aviso: o primeiro logon não pôde ser preparado; com chave OEM o WinProvision pode não ser instalado: {ex.Message}");
        }
    }

    private static async Task HookSetupCompleteAsync(IWinPePartitionFileSystem fileSystem, string windowsRoot, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(windowsRoot, "Windows", "Setup", "Scripts");
        var target = Path.Combine(folder, "SetupComplete.cmd");
        var hasOriginal = fileSystem.FileExists(target);
        if (hasOriginal)
        {
            if (fileSystem.ReadAllText(target)?.Contains(WinPeFirstRun.SetupCompleteScript, StringComparison.OrdinalIgnoreCase) == true)
                return;

            // Cópia byte a byte: o script do $OEM$ pode estar em ANSI ou OEM.
            await fileSystem.CopyFileAsync(target, Path.Combine(folder, OriginalSetupComplete), cancellationToken).ConfigureAwait(false);
        }

        fileSystem.CreateDirectory(folder);
        fileSystem.WriteAllText(target,
            "@echo off\r\n"
            + $"\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -ExecutionPolicy Bypass -File \"{InstalledFolder}\\{WinPeFirstRun.SetupCompleteScript}\"\r\n"
            + (hasOriginal ? $"call \"%~dp0{OriginalSetupComplete}\"\r\n" : string.Empty));
    }

    private static void HookFirstLogon(IWinPePartitionFileSystem fileSystem, string windowsRoot)
    {
        var panther = Path.Combine(windowsRoot, "Windows", "Panther");
        var primary = Path.Combine(panther, "unattend.xml");
        var current = fileSystem.ReadAllText(primary);
        if (AddFirstLogonCommand(current) is not { } updated)
            return;

        fileSystem.CreateDirectory(Path.Combine(panther, "Unattend"));
        fileSystem.WriteAllText(primary, updated);
        fileSystem.WriteAllText(Path.Combine(panther, "Unattend", "unattend.xml"), updated);
    }

    /// <summary>O arquivo de resposta com o comando em primeiro lugar, ou nulo quando ele já está lá.</summary>
    internal static string? AddFirstLogonCommand(string? answerXml)
    {
        XDocument document;
        if (string.IsNullOrWhiteSpace(answerXml))
        {
            document = new XDocument(new XElement(Ns + "unattend"));
        }
        else
        {
            if (answerXml.Contains(WinPeFirstRun.FirstLogonScript, StringComparison.OrdinalIgnoreCase))
                return null;

            using var text = new StringReader(answerXml.TrimStart('\uFEFF'));
            using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersFromEntities = 0 });
            // Os scripts embutidos no arquivo dependem dos espaços e das quebras de linha.
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        var root = document.Root!;
        if (root.Name != Ns + "unattend")
            throw new XmlException("o arquivo de resposta não tem a raiz 'unattend' esperada.");

        var settings = root.Elements(Ns + "settings").FirstOrDefault(e => (string?)e.Attribute("pass") == "oobeSystem");
        if (settings is null)
        {
            settings = new XElement(Ns + "settings", new XAttribute("pass", "oobeSystem"));
            if (root.Elements(Ns + "settings").LastOrDefault() is { } last)
                last.AddAfterSelf(settings);
            else
                root.AddFirst(settings);
        }

        var component = settings.Elements(Ns + "component").FirstOrDefault(e => (string?)e.Attribute("name") == Component
            && string.Equals((string?)e.Attribute("processorArchitecture"), "amd64", StringComparison.OrdinalIgnoreCase));
        if (component is null)
        {
            component = new XElement(Ns + "component",
                new XAttribute("name", Component),
                new XAttribute("processorArchitecture", "amd64"),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"));
            settings.Add(component);
        }

        var commands = component.Element(Ns + "FirstLogonCommands");
        if (commands is null)
        {
            commands = new XElement(Ns + "FirstLogonCommands");
            component.Add(commands);
        }

        // Primeiro da fila: um comando do arquivo pode reiniciar o computador ou depender do WinProvision.
        foreach (var order in commands.Elements(Ns + "SynchronousCommand").Elements(Ns + "Order"))
        {
            if (int.TryParse(order.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                order.Value = (number + 1).ToString(CultureInfo.InvariantCulture);
        }

        var skipProfile = answerXml?.Contains(WinPeFirstRun.AnswerFileMarker, StringComparison.Ordinal) == true
            ? " " + WinPeFirstRun.SkipProfileSwitch
            : string.Empty;
        commands.AddFirst(new XElement(Ns + "SynchronousCommand",
            new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName),
            new XAttribute(Wcm + "action", "add"),
            new XElement(Ns + "Order", "1"),
            new XElement(Ns + "CommandLine",
                $"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File {InstalledFolder}\\{WinPeFirstRun.FirstLogonScript}{skipProfile}")));

        // O arquivo é regravado em UTF-8, seja qual for a codificação declarada na origem.
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString(SaveOptions.DisableFormatting);
    }
}
