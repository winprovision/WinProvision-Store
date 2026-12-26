using System.Text;
using System.Text.Json;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Cli.Commands;

/// <summary><c>winprovision unattend presets|plan|generate|bundle|validate</c>.</summary>
internal sealed class UnattendCommands(CliContext context)
{
    private const string Source = "unattend";

    public async Task<int> UnattendAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"unattend {cli.Subcommand}";
        try
        {
            return cli.Subcommand switch
            {
                "presets" => Presets(cli, command),
                "plan" => await ExportPlanAsync(cli, command, ct),
                "generate" => await GenerateAsync(cli, command, ct),
                "bundle" => await BundleAsync(cli, command, ct),
                _ => Validate(cli, command),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(cli, command, ExitCodes.Failure, "io", ex.Message);
        }
    }

    private int Presets(CliArguments cli, string command)
    {
        var items = UnattendPresets.All
            .Select(p => new CliItem("preset", Source, p.Id, Localized(cli, p.Name), null, null, null, Localized(cli, p.Description)))
            .ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success", $"{items.Count} predefinições.", items);
    }

    private async Task<int> ExportPlanAsync(CliArguments cli, string command, CancellationToken ct)
    {
        var source = LoadPlan(cli);
        if (source.Plan is not { } plan)
            return Fail(cli, command, ExitCodes.Usage, source.Code, source.Message);

        // O plano é editado à mão: nunca sobrescreve um que já exista.
        var path = Path.GetFullPath(cli.Value("out")!);
        if (File.Exists(path))
            return Fail(cli, command, ExitCodes.Usage, "out", $"'{path}' já existe.");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, UnattendPlanStore.ToEditableJson(plan), new UTF8Encoding(false), ct);

        var items = Summary(cli, plan).Concat(source.Warnings.Select(w => Warning(cli, w))).ToList();
        if (UnattendPlanStore.HasSecrets(plan))
        {
            items.Add(Warning(cli, new("plan.secrets",
                "The product key, passwords and Wi-Fi profile XML were not written; add them to the plan before generating.")));
        }

        return context.Emit(cli, command, ExitCodes.Success, "Success", $"Plano gravado em '{path}'.", items);
    }

    private async Task<int> GenerateAsync(CliArguments cli, string command, CancellationToken ct)
    {
        var source = LoadPlan(cli);
        if (source.Plan is not { } plan)
            return Fail(cli, command, ExitCodes.Usage, source.Code, source.Message);

        // Um caminho terminado em .xml é o arquivo; qualquer outro é a pasta de destino.
        var output = cli.Value("out")!;
        var path = Path.GetFullPath(output.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
            ? output
            : Path.Combine(output, plan.OutputOptions.FileName));
        if (cli.Has("not-autounattend") && !string.Equals(Path.GetFileName(path), plan.OutputOptions.FileName, StringComparison.OrdinalIgnoreCase))
            return Fail(cli, command, ExitCodes.Usage, "out", "Com --not-autounattend, --out deve ser uma pasta ou um arquivo notautounattend.xml.");

        byte[] content;
        try
        {
            content = UnattendXmlBuilder.BuildBytes(plan);
        }
        catch (UnattendException ex)
        {
            return Fail(cli, command, ExitCodes.Usage, "plan", ex.Message);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content, ct);

        var warnings = Summary(cli, plan)
            .Concat(source.Warnings.Concat(UnattendValidator.Validate(plan).Warnings).Select(w => Warning(cli, w))).ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success", $"Arquivo de resposta gravado em '{path}'.", warnings);
    }

    private async Task<int> BundleAsync(CliArguments cli, string command, CancellationToken ct)
    {
        var source = LoadPlan(cli);
        if (source.Plan is not { } plan)
            return Fail(cli, command, ExitCodes.Usage, source.Code, source.Message);
        var targetDirectory = Path.GetFullPath(cli.Value("out")!);

        byte[]? profileBytes = null;
        var assets = new List<UnattendBundleAsset>();
        if (cli.Value("profile") is { Length: > 0 } profilePath)
        {
            var fullProfilePath = Path.GetFullPath(profilePath);
            if (!File.Exists(fullProfilePath))
                return Fail(cli, command, ExitCodes.Usage, "profile", $"Perfil não encontrado: '{fullProfilePath}'.");

            var json = await File.ReadAllTextAsync(fullProfilePath, ct);
            var parsed = ProvisioningProfileSerializer.Parse(json);
            if (!parsed.IsSuccess || parsed.Value is null)
                return Fail(cli, command, ExitCodes.Usage, "profile", parsed.Message ?? "Perfil inválido.");

            profileBytes = new UTF8Encoding(false).GetBytes(ProvisioningProfileSerializer.Serialize(parsed.Value));
            var profileFolder = Path.GetDirectoryName(fullProfilePath)!;

            foreach (var item in parsed.Value.Appearance.Wallpaper?.Items ?? [])
            {
                if (item.RelativePath is { } rel && ProvisioningProfileValidator.IsSafeRelativePath(rel))
                {
                    var src = Path.GetFullPath(rel, profileFolder);
                    if (File.Exists(src))
                        assets.Add(new UnattendBundleAsset(src, rel));
                }
            }

            if (parsed.Value.Software.Office?.ConfigurationFile?.RelativePath is { } officeRel
                && ProvisioningProfileValidator.IsSafeRelativePath(officeRel))
            {
                var src = Path.GetFullPath(officeRel, profileFolder);
                if (File.Exists(src))
                    assets.Add(new UnattendBundleAsset(src, officeRel));
            }
        }

        string[] drivers = cli.Value("drivers") is { Length: > 0 } driverFolder ? [Path.GetFullPath(driverFolder)] : [];
        var msi = cli.Value("msi") is { Length: > 0 } msiPath ? Path.GetFullPath(msiPath) : null;

        UnattendMediaBundleResult result;
        try
        {
            result = UnattendMediaBundleBuilder.Export(new UnattendMediaBundleOptions
            {
                Plan = plan,
                TargetDirectory = targetDirectory,
                ProfileJsonBytes = profileBytes,
                ProfileAssets = assets,
                MsiPath = msi,
                LocalDriverFolders = drivers,
            });
        }
        catch (UnattendException ex)
        {
            return Fail(cli, command, ExitCodes.Usage, "bundle", ex.Message);
        }

        var items = result.Files
            .Select(f => new CliItem("file", Source, f.RelativePath, f.RelativePath, null, null, null, $"{f.SizeBytes} bytes • sha256:{f.Sha256}"))
            .Concat(Summary(cli, plan))
            .Concat(source.Warnings.Concat(result.Warnings).Select(w => Warning(cli, w)))
            .ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success",
            $"Mídia zero-touch preparada em '{result.TargetDirectory}' ({result.Files.Count} arquivo(s)).", items);
    }

    /// <summary>Plano de origem (<c>--preset</c>, <c>--plan</c> ou <c>--from-xml</c>) já com as sobrescritas da linha de comando.</summary>
    private static PlanSource LoadPlan(CliArguments cli)
    {
        var plan = default(UnattendPlan);
        IReadOnlyList<UnattendIssue> warnings = [];
        try
        {
            if (cli.Value("preset") is { } name)
            {
                plan = UnattendPresets.All.FirstOrDefault(p =>
                    string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Create();
                if (plan is null)
                    return Invalid("preset", $"Predefinição desconhecida: '{name}'. Use: {string.Join(", ", UnattendPresets.All.Select(p => p.Id))}.");
            }
            else
            {
                var option = cli.Has("plan") ? "plan" : "from-xml";
                var path = Path.GetFullPath(cli.Value(option)!);
                if (!File.Exists(path))
                    return Invalid(option, $"Arquivo não encontrado: '{path}'.");

                if (option == "plan")
                {
                    var json = UnattendXmlImporter.ReadFile(path);
                    plan = IsPlan(json) ? UnattendPlanStore.FromJson(json) : null;
                    if (plan is null)
                        return Invalid(option, $"'{path}' não é um plano de arquivo de resposta.");
                }
                else
                {
                    (plan, warnings) = UnattendXmlImporter.ImportFile(path);
                }
            }
        }
        catch (JsonException ex)
        {
            return Invalid("plan", $"Plano inválido: {ex.Message}");
        }
        catch (UnattendException ex)
        {
            return Invalid("source", ex.Message);
        }

        var general = plan.General;
        if (cli.Value("edition") is { } edition)
        {
            general = general with
            {
                Edition = UnattendCatalogs.Editions.FirstOrDefault(e => string.Equals(e.Id, edition, StringComparison.OrdinalIgnoreCase))?.Id ?? edition,
            };
        }

        if (cli.Value("computer-name") is { } computer)
            general = general with { ComputerName = computer };
        if (cli.Value("language") is { } language)
            general = general with { DisplayLanguage = language };
        if (cli.Has("bypass-win11"))
            general = general with { BypassWindows11Requirements = true };

        var disk = cli.Has("ask-disk")
            ? plan.DiskAndPe with { PeMode = UnattendPeMode.GeneratedScript, AskTargetDisk = true }
            : plan.DiskAndPe;
        var output = cli.Has("not-autounattend") ? plan.OutputOptions with { UseNotAutounattendName = true } : plan.OutputOptions;
        return new(plan with { General = general, DiskAndPe = disk, OutputOptions = output }, warnings, "", "");

        static PlanSource Invalid(string code, string message) => new(null, [], code, message);
    }

    /// <summary>Sem nenhuma seção conhecida o JSON viraria o plano padrão, que apaga o disco 0.</summary>
    private static bool IsPlan(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.EnumerateObject().Any(p => p.Name is
                nameof(UnattendPlan.General) or nameof(UnattendPlan.DiskAndPe) or nameof(UnattendPlan.AccountsAndNetwork)
                or nameof(UnattendPlan.Appearance) or nameof(UnattendPlan.System) or nameof(UnattendPlan.AppsAndScripts));
    }

    private sealed record PlanSource(UnattendPlan? Plan, IReadOnlyList<UnattendIssue> Warnings, string Code, string Message);

    private int Validate(CliArguments cli, string command)
    {
        var path = Path.GetFullPath(cli.Positional(0)!);
        if (!File.Exists(path))
            return Fail(cli, command, ExitCodes.Usage, "file", $"Arquivo não encontrado: '{path}'.");

        UnattendValidationResult result;
        try
        {
            var xml = UnattendXmlImporter.ReadFile(path);
            result = UnattendValidator.ValidateXml(xml);
            if (result.IsValid)
            {
                // Arquivos gerados aqui também passam pelas regras do plano (contas, disco, nome do computador).
                var imported = UnattendXmlImporter.Import(xml);
                if (!imported.Warnings.Any(w => w.Code == "import.foreign"))
                {
                    var plan = UnattendValidator.Validate(imported.Plan);
                    result = new(plan.Errors, [.. result.Warnings.Concat(plan.Warnings).Concat(imported.Warnings).DistinctBy(w => w.Code)]);
                }
            }
        }
        catch (UnattendException ex)
        {
            return Fail(cli, command, ExitCodes.Usage, "xml", ex.Message);
        }

        var warnings = result.Warnings.Select(w => Warning(cli, w)).ToList();
        return result.IsValid
            ? context.Emit(cli, command, ExitCodes.Success, "Success", $"XML válido: '{path}'.", warnings)
            : context.Emit(cli, command, ExitCodes.Usage, "Failed", $"XML inválido: '{path}'.", warnings,
                [.. result.Errors.Select(e => new CliFailure(Source, e.Code, cli.Has("json") ? e.Message : CliTranslations.Text(e)))]);
    }

    private static string Localized(CliArguments cli, string text) => cli.Has("json") ? text : CliTranslations.Text(text);

    private static IEnumerable<CliItem> Summary(CliArguments cli, UnattendPlan plan) =>
        UnattendPlanSummary.Describe(plan).Select((line, i) => new CliItem("summary", Source, $"{i + 1}",
            cli.Has("json") ? line.ToString() : CliTranslations.Text(line), null, null, null, null));

    private static CliItem Warning(CliArguments cli, UnattendIssue issue) =>
        new("warning", Source, issue.Code, issue.Field ?? issue.Code, null, null, "Warning",
            cli.Has("json") ? issue.Message : CliTranslations.Text(issue));

    private int Fail(CliArguments cli, string command, int exitCode, string code, string message) =>
        context.Emit(cli, command, exitCode, "Failed", null, null, [new CliFailure(Source, code, message)]);
}
