// Porte adaptado de UniGetUI.PackageEngine.Classes.Manager.Classes.BundleImportFilter — Copyright (c) 2025 Martí Climent — MIT License.
// Origem: https://github.com/Devolutions/UniGetUI. Ver THIRD-PARTY-NOTICES.md (BLOCO-43).
// Revisa o que uma coleção pede além de instalar o pacote. O WinProvision Store segue o padrão do UniGetUI:
// argumentos personalizados e comandos pré/pós operação vindos de arquivo são removidos na importação,
// salvo quando explicitamente permitidos pelas configurações do usuário.
using System.Text.Json.Nodes;
using WinProvision.Contracts.Settings;

namespace WinProvision.Platform.InstallOptions;

public sealed record BundleFinding(string Label, string Value, bool HighRisk, bool Removed, bool KeptByPermission = false);

/// <summary>O que o usuário permitiu manter de um arquivo de coleção. Padrão: nada (remove tudo).</summary>
public sealed record BundleImportPolicy(bool Arguments = false, bool Commands = false)
{
    public static readonly BundleImportPolicy Default = new();

    /// <summary>Configuração ilegível ou ausente equivale a "nada permitido".</summary>
    public static BundleImportPolicy FromSettings(InstallOptionsSettings? settings) =>
        settings is null
            ? Default
            : new BundleImportPolicy(
                Arguments: settings.AllowCustomArguments && settings.AllowImportingArguments,
                Commands: settings.AllowPrePostCommands && settings.AllowImportingCommands);
}

public sealed record BundleReportPackage(string Name, string Id, string Manager, IReadOnlyList<BundleFinding> Findings)
{
    public bool HasHighRisk => Findings.Any(finding => finding.HighRisk);
}

public sealed record BundleSecurityReport(IReadOnlyList<BundleReportPackage> Packages)
{
    public bool IsEmpty => Packages.Count == 0;

    public bool HasHighRisk => Packages.Any(package => package.HasHighRisk);
}

public static class BundleImportFilter
{
    private static readonly (string Field, string Label)[] ArgumentLists =
    [
        ("CustomParameters_Install", "Custom arguments for installation"),
        ("CustomParameters_Update", "Custom arguments for update"),
        ("CustomParameters_Uninstall", "Custom arguments for uninstallation"),
    ];

    private static readonly (string Field, string Label)[] Commands =
    [
        ("PreInstallCommand", "Command before installation"),
        ("PostInstallCommand", "Command after installation"),
        ("PreUpdateCommand", "Command before update"),
        ("PostUpdateCommand", "Command after update"),
        ("PreUninstallCommand", "Command before uninstallation"),
        ("PostUninstallCommand", "Command after uninstallation"),
    ];

    /// <summary>Verdadeiro quando o valor não tem caracteres que o cmd.exe interprete.</summary>
    public static bool IsSafeValue(string value) =>
        value.Length > 0 && value[0] != '-' && value.All(c => char.IsAsciiLetterOrDigit(c) || "._+- ()".Contains(c));

    /// <summary>Remove de <paramref name="options"/> o que não pode vir de um arquivo e devolve os achados (chaves de idioma em inglês).</summary>
    public static List<BundleFinding> Apply(JsonObject options, BundleImportPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        policy ??= BundleImportPolicy.Default;
        var findings = new List<BundleFinding>();

        foreach (var (field, label) in ArgumentLists)
        {
            var values = Strings(options, field);
            if (values.Count > 0)
                Report(findings, options, field, label, string.Join(", ", values), policy.Arguments);
        }

        // Processos a encerrar não têm permissão própria: continuam sempre removidos.
        var kill = Strings(options, "KillBeforeOperation");
        if (kill.Count > 0)
            Report(findings, options, "KillBeforeOperation", "Processes stopped before the operation", string.Join(", ", kill), keep: false);

        foreach (var (field, label) in Commands)
        {
            var value = Text(options, field);
            if (value.Length > 0)
                Report(findings, options, field, label, value, policy.Commands);
        }

        var installerArguments = Text(options, "CustomArguments");
        if (installerArguments.Length > 0)
            Report(findings, options, "CustomArguments", "Arguments for the installer", installerArguments, policy.Arguments);

        var version = Text(options, "Version");
        if (version.Length > 0 && !IsSafeValue(version))
        {
            findings.Add(new BundleFinding("Requested version", version, HighRisk: true, Removed: true));
            options.Remove("Version");
        }

        if (Flag(options, "SkipHashCheck"))
            findings.Add(new BundleFinding("Integrity check of the installer disabled", "", HighRisk: true, Removed: false));
        if (Flag(options, "RunAsAdministrator"))
            findings.Add(new BundleFinding("Runs as administrator", "", HighRisk: false, Removed: false));

        var location = Text(options, "CustomInstallLocation");
        if (location.Length > 0)
        {
            findings.Add(new BundleFinding("Custom installation location", location, HighRisk: false, Removed: true));
            options.Remove("CustomInstallLocation");
        }

        return findings;
    }

    /// <summary>Resumo curto em texto para avisos da CLI e mensagem do item quando o filtro removeu campos.</summary>
    public static string? FormatRemovedWarning(IReadOnlyList<BundleFinding> findings)
    {
        var removed = findings.Where(f => f.Removed).Select(f => f.Label).Distinct(StringComparer.Ordinal).ToList();
        return removed.Count == 0
            ? null
            : $"opções removidas pela política de segurança: {string.Join(", ", removed)}";
    }

    public static string Text(JsonObject options, string field) =>
        options[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    public static bool Flag(JsonObject options, string field) =>
        options[field] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    public static List<string> Strings(JsonObject options, string field) =>
        options[field] is JsonArray array
            ? array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : "")
                .Where(text => text.Length > 0).ToList()
            : [];

    private static void Report(List<BundleFinding> findings, JsonObject options, string field, string label, string value, bool keep)
    {
        findings.Add(new BundleFinding(label, value, HighRisk: true, Removed: !keep, KeptByPermission: keep));
        if (!keep)
            options.Remove(field);
    }
}
