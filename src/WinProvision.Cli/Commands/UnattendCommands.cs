using System.Text;
using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Providers.Provisioning.Profile;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Cli.Commands;

/// <summary><c>winprovision unattend presets|generate|bundle|validate</c>.</summary>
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
            .Select(p => new CliItem("preset", Source, p.Id, p.Name, null, null, null, p.Description))
            .ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success", $"{items.Count} predefinições.", items);
    }

    private async Task<int> GenerateAsync(CliArguments cli, string command, CancellationToken ct)
    {
        var name = cli.Value("preset")!;
        var preset = UnattendPresets.All.FirstOrDefault(p =>
            string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return Fail(cli, command, ExitCodes.Usage, "preset", $"Predefinição desconhecida: '{name}'. Use: {string.Join(", ", UnattendPresets.All.Select(p => p.Id))}.");

        var plan = preset.Create() with { OutputOptions = new() { UseNotAutounattendName = cli.Has("not-autounattend") } };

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

        var warnings = UnattendValidator.Validate(plan).Warnings.Select(Warning).ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success", $"Arquivo de resposta gravado em '{path}'.", warnings);
    }

    private async Task<int> BundleAsync(CliArguments cli, string command, CancellationToken ct)
    {
        var name = cli.Value("preset")!;
        var preset = UnattendPresets.All.FirstOrDefault(p =>
            string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return Fail(cli, command, ExitCodes.Usage, "preset", $"Predefinição desconhecida: '{name}'. Use: {string.Join(", ", UnattendPresets.All.Select(p => p.Id))}.");

        var plan = preset.Create() with { OutputOptions = new() { UseNotAutounattendName = cli.Has("not-autounattend") } };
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
            .Concat(result.Warnings.Select(Warning))
            .ToList();
        return context.Emit(cli, command, ExitCodes.Success, "Success",
            $"Mídia zero-touch preparada em '{result.TargetDirectory}' ({result.Files.Count} arquivo(s)).", items);
    }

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

        var warnings = result.Warnings.Select(Warning).ToList();
        return result.IsValid
            ? context.Emit(cli, command, ExitCodes.Success, "Success", $"XML válido: '{path}'.", warnings)
            : context.Emit(cli, command, ExitCodes.Usage, "Failed", $"XML inválido: '{path}'.", warnings,
                [.. result.Errors.Select(e => new CliFailure(Source, e.Code, e.Message))]);
    }

    private static CliItem Warning(UnattendIssue issue) =>
        new("warning", Source, issue.Code, issue.Code, null, null, "Warning", issue.Message);

    private int Fail(CliArguments cli, string command, int exitCode, string code, string message) =>
        context.Emit(cli, command, exitCode, "Failed", null, null, [new CliFailure(Source, code, message)]);
}
