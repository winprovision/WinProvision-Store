using WinProvision.Cli.Parsing;
using WinProvision.Contracts.Operations;
using WinProvision.Providers.Provisioning.Office;
using WinProvision.Cli.Runtime;
using static WinProvision.Cli.Commands.CliContext;

namespace WinProvision.Cli.Commands;

/// <summary>Microsoft Office.</summary>
internal sealed class OfficeCommands(CliContext context)
{
    private readonly CliServices services = context.Services;

    /// <summary><c>winprovision office install|download|export-xml</c> (BLOCO-85).</summary>
    public async Task<int> OfficeAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"office {cli.Subcommand}";
        var product = cli.Value("product")!;
        var plan = new OfficeDeploymentPlan(
            product,
            cli.Value("lang") is { } languages ? CliParser.SplitList(languages) : ["pt-br"],
            cli.Value("exclude") is { } excluded ? CliParser.SplitList(excluded) : [],
            cli.Value("channel") ?? OfficeCatalog.DefaultChannel(product),
            cli.Value("arch") ?? "64",
            RemoveMsi: cli.Has("remove-msi"),
            UpdatesEnabled: !cli.Has("no-updates"));

        // Valida o plano antes de qualquer download; é também o conteúdo do export-xml.
        var xml = OfficeConfigurationBuilder.Build(plan);
        if (!xml.IsSuccess || xml.Value is null)
            return context.EmitOperation(cli, command, product, OperationResult.Fail(xml.ErrorCode, xml.Message ?? "Configuração do Office inválida."));

        if (cli.Subcommand == "export-xml")
        {
            var path = Path.GetFullPath(cli.Value("out")!);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, xml.Value, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return context.EmitOperation(cli, command, product,
                    OperationResult.Fail(OperationErrorCode.Unknown, $"Não foi possível gravar '{path}': {ex.Message}"));
            }

            return context.EmitOperation(cli, command, product, OperationResult.Ok($"Configuração gravada em '{path}'."));
        }

        // Origem explícita (modo pinado) vale por inteiro; sem nenhuma, o ODT é localizado ou instalado pelo WinGet.
        var url = cli.Value("odt-url") ?? Environment.GetEnvironmentVariable("WINPROVISION_ODT_URL");
        var sha256 = cli.Value("odt-sha256") ?? Environment.GetEnvironmentVariable("WINPROVISION_ODT_SHA256");
        OfficeDeploymentToolSource? tool = null;
        if (!string.IsNullOrWhiteSpace(url) || !string.IsNullOrWhiteSpace(sha256))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var toolUrl) || string.IsNullOrWhiteSpace(sha256))
                return context.EmitOperation(cli, command, product, OperationResult.Fail(OperationErrorCode.InvalidArgument,
                    "Origem do ODT incompleta: informe --odt-url <https> junto de --odt-sha256 <hash> (ou WINPROVISION_ODT_URL e WINPROVISION_ODT_SHA256)."));
            tool = new OfficeDeploymentToolSource(toolUrl, sha256.Trim());
        }

        if (services.Provisioning is not { } provisioning)
            return context.EmitOperation(cli, command, product,
                OperationResult.Fail(OperationErrorCode.NotSupported, "O motor do Office não está disponível."));

        var result = cli.Subcommand == "download"
            ? await provisioning.DownloadOfficeAsync(tool, plan, Path.GetFullPath(cli.Value("out")!), context.ProgressFor(cli), ct)
            : await provisioning.InstallOfficeAsync(tool, plan, context.ProgressFor(cli), ct);
        return context.EmitOperation(cli, command, product, result);
    }
}
