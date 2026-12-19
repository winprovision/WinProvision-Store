using WinProvision.Cli.Output;
using WinProvision.Cli.Parsing;
using WinProvision.Providers.Provisioning.Unattend;

namespace WinProvision.Cli.Commands;

/// <summary><c>winprovision unattend presets|generate|validate</c>.</summary>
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
