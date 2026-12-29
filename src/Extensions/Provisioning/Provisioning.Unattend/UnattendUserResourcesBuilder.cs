using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Variáveis de ambiente, associações de arquivo e unidades de rede.</summary>
internal static class UnattendUserResourcesBuilder
{
    internal static void AddSteps(UnattendBuildContext c)
    {
        var s = c.Plan.System;
        foreach (var v in s.EnvironmentVariables)
        {
            var command = $"[Environment]::SetEnvironmentVariable({PsQuote(v.Name)}, {PsQuote(v.Value)}, '{(v.Machine ? "Machine" : "User")}');";
            if (v.Machine)
                c.System.Add(command);
            else
                c.UserOnce.Add(command);
        }

        AddAssociations(c, s.FileAssociations);
        AddDrives(c, s.NetworkDrives);
        AddTerminal(c, s.Terminal);
    }

    /// <summary>Importadas no <c>specialize</c>, valem para todas as contas criadas depois.</summary>
    private static void AddAssociations(UnattendBuildContext c, IReadOnlyList<UnattendFileAssociation> items)
    {
        if (items.Count == 0)
            return;

        var root = new XElement("DefaultAssociations", items.Select(item => new XElement("Association",
            new XAttribute("Identifier", item.Extension),
            new XAttribute("ProgId", item.ProgId),
            new XAttribute("ApplicationName", string.IsNullOrWhiteSpace(item.ApplicationName) ? item.ProgId : item.ApplicationName))));
        var path = c.Embed("DefaultAssociations.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root);
        c.System.Add($"dism.exe /Online /Import-DefaultAppAssociations:\"{path}\";");
    }

    /// <summary>Conexão persistente no perfil padrão, sem credencial.</summary>
    private static void AddDrives(UnattendBuildContext c, IReadOnlyList<UnattendNetworkDrive> drives)
    {
        foreach (var drive in drives)
        {
            var letter = char.ToUpperInvariant(drive.Letter[0]);
            var path = drive.Path.TrimEnd('\\');
            var key = $@"Registry::HKU\DefaultUser\Network\{letter}";
            c.DefaultUser.Add($"New-Item -Path '{key}' -Force;\n" + string.Join('\n', new (string Name, string Type, string Value)[]
            {
                ("RemotePath", "String", PsQuote(path)),
                ("UserName", "String", "''"),
                ("ProviderName", "String", "'Microsoft Windows Network'"),
                ("ProviderType", "DWord", "131072"),
                ("ConnectionType", "DWord", "1"),
                ("DeferFlags", "DWord", "4"),
            }.Select(v => $"Set-ItemProperty -LiteralPath '{key}' -Name '{v.Name}' -Type '{v.Type}' -Value {v.Value};")));

            if (drive.Label.Length > 0)
            {
                var mount = PsQuote(@"Registry::HKU\DefaultUser\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\" + path.Replace('\\', '#'));
                c.DefaultUser.Add($"New-Item -Path {mount} -Force;\nSet-ItemProperty -LiteralPath {mount} -Name '_LabelFromReg' -Value {PsQuote(drive.Label)};");
            }
        }
    }

    private static void AddTerminal(UnattendBuildContext c, UnattendTerminal terminal)
    {
        if (terminal.IsEmpty)
            return;

        var values = new JsonObject
        {
            ["defaultProfile"] = terminal.DefaultProfile,
            ["colorScheme"] = terminal.ColorScheme,
            ["fontFace"] = terminal.FontFace,
            ["fontSize"] = terminal.FontSize,
        };
        c.Embed("TerminalSettings.json", values.ToJsonString());
        // No primeiro logon, com o usuário já criado; o script cuida da nova tentativa.
        c.FirstLogon.InvokeFile(c.EmbedResource("TerminalSettings.ps1"));
    }

    private static string PsQuote(string value) => UnattendXmlBuilder.PsQuote(value);
}
