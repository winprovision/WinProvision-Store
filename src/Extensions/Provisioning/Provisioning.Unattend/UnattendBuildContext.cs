// Estrutura e comandos adaptados de unattend-generator (modifier/*.cs).
// Copyright (c) 2024-2026 Christoph Schneegans. MIT License.
using System.Text;
using System.Xml.Linq;
using static WinProvision.Providers.Provisioning.Unattend.UnattendXmlBuilder;

namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Estado de uma única geração, passado explicitamente aos módulos especialistas.</summary>
internal sealed class UnattendBuildContext(UnattendPlan plan)
{
    internal UnattendScriptSequence System { get; } = new("Specialize.ps1", "Running scripts to customize your Windows installation.", ScriptsFolder + @"\Specialize.log");
    internal UnattendScriptSequence DefaultUser { get; } = new("DefaultUser.ps1", "Running scripts to modify the default user registry hive.", ScriptsFolder + @"\DefaultUser.log");
    internal UnattendScriptSequence FirstLogon { get; } = new("FirstLogon.ps1", "Running scripts to finalize your Windows installation.", ScriptsFolder + @"\FirstLogon.log");
    internal UnattendScriptSequence UserOnce { get; } = new("UserOnce.ps1", "Running scripts to configure this user account.", @"$env:TEMP\UserOnce.log");
    internal List<XElement> Files { get; } = [];

    internal UnattendPlan Plan => plan;
    internal UnattendGeneralSection General => plan.General;
    internal UnattendAccountsSection Accounts => plan.AccountsAndNetwork;

    internal string WindowStyle => General.HidePowerShellWindows ? "Hidden" : "Normal";

    internal string InvokeScript(string path) =>
        $"powershell.exe -WindowStyle \"{WindowStyle}\" -ExecutionPolicy \"Unrestricted\" -NoProfile -File \"{path}\"";

    internal string Embed(string name, string content)
    {
        var path = $@"{ScriptsFolder}\{name}";
        Files.Add(new XElement(UnattendXmlBuilder.Extensions + "File", new XAttribute("path", path), content.ReplaceLineEndings("\n")));
        return path;
    }

    internal string EmbedResource(string name)
    {
        using var stream = typeof(UnattendBuildContext).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Resource '{name}' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Embed(name, reader.ReadToEnd());
    }

    internal void MachineRegistry(string key, string name, int value) =>
        System.Add(Invariant($"reg.exe add \"HKLM\\{key}\" /v \"{name}\" /t REG_DWORD /d {value} /f;"));

    internal void DefaultRegistry(string key, string name, int value) =>
        DefaultUser.Add(Invariant($"reg.exe add \"HKU\\DefaultUser\\{key}\" /v \"{name}\" /t REG_DWORD /d {value} /f;"));

    internal void ScheduledTask(string name)
    {
        var path = EmbedResource($"{name}.xml");
        System.Add($"Register-ScheduledTask -TaskName '{name}' -Xml $( Get-Content -LiteralPath '{path}' -Raw );");
    }

    internal XElement Component(string name, params object?[] content) => new(Ns + "component",
        new XAttribute("name", name),
        new XAttribute("processorArchitecture", General.Architecture.ToString().ToLowerInvariant()),
        new XAttribute("publicKeyToken", "31bf3856ad364e35"),
        new XAttribute("language", "neutral"),
        new XAttribute("versionScope", "nonSxS"),
        content);

    internal static XElement E(string name, params object?[] content) => new(Ns + name, content);

    internal static XElement? Commands(string container, string item, string leaf, IReadOnlyList<string> commands) =>
        commands.Count == 0
            ? null
            : new XElement(Ns + container, commands.Select((command, index) => new XElement(Ns + item,
                new XAttribute(Wcm + "action", "add"),
                E("Order", index + 1),
                E(leaf, command))));
}
