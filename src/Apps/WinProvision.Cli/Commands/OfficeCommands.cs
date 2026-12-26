using WinProvision.Cli.Output;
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

    /// <summary><c>winprovision office install|download|export-xml|uninstall|odt</c>.</summary>
    public async Task<int> OfficeAsync(CliArguments cli, CancellationToken ct)
    {
        var command = $"office {cli.Subcommand}";
        if (cli.Subcommand is "odt status" or "odt install")
            return await OdtAsync(cli, command, ct);
        if (cli.Subcommand == "uninstall")
            return await UninstallAsync(cli, command, ct);

        var configPath = cli.Value("config") is { } file ? Path.GetFullPath(file) : null;
        var outputPath = cli.Value("out") is { } output ? Path.GetFullPath(output) : null;
        var product = cli.Value("product") ?? Path.GetFileName(configPath)!;

        // Valida antes de qualquer download; o XML do plano é também o conteúdo do export-xml.
        OfficeDeploymentPlan? plan = configPath is null ? PlanFrom(cli, product) : null;
        var xml = plan is null ? OfficeConfigurationBuilder.Load(configPath!) : OfficeConfigurationBuilder.Build(plan);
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
            return Unavailable(cli, command, product);

        OperationResult result;
        using (var progress = context.ProgressFor(cli, product))
        {
            result = (cli.Subcommand, plan) switch
            {
                ("download", null) => await provisioning.DownloadOfficeFromConfigAsync(tool, configPath!, outputPath, progress, ct),
                ("download", _) => await provisioning.DownloadOfficeAsync(tool, plan, outputPath!, progress, ct),
                (_, null) => await provisioning.InstallOfficeFromConfigAsync(tool, configPath!, progress, ct),
                _ => await provisioning.InstallOfficeAsync(tool, plan, progress, ct),
            };
        }

        return context.EmitOperation(cli, command, product, result);
    }

    private static OfficeDeploymentPlan PlanFrom(CliArguments cli, string product) => new(
        product,
        cli.Value("lang") is { } languages ? CliParser.SplitList(languages) : ["pt-br"],
        cli.Value("exclude") is { } excluded ? CliParser.SplitList(excluded) : [],
        cli.Value("channel") ?? OfficeCatalog.DefaultChannel(product),
        cli.Value("arch") ?? "64",
        RemoveMsi: cli.Has("remove-msi"),
        UpdatesEnabled: !cli.Has("no-updates"))
    {
        AdditionalProducts = cli.Value("add-product") is { } extra
            ? [.. CliParser.SplitList(extra).Select(id => new OfficeProduct(id))]
            : [],
        Version = cli.Value("version"),
        MigrateArch = cli.Has("migrate-arch"),
        DisplayLevel = string.Equals(cli.Value("display"), "full", StringComparison.OrdinalIgnoreCase) ? "Full" : "None",
        ForceAppShutdown = cli.Has("force-shutdown"),
        PinIconsToTaskbar = cli.Has("pin-taskbar"),
        LoggingLevel = cli.Value("logging") is { } level
            ? string.Equals(level, "off", StringComparison.OrdinalIgnoreCase) ? "Off" : "Standard"
            : null,
        LoggingPath = cli.Value("log-path"),
        SharedComputerLicensing = cli.Has("shared-licensing"),
        AutoActivate = cli.Has("auto-activate"),
        UpdatePath = cli.Value("update-path"),
        UpdateTargetVersion = cli.Value("target-version"),
    };

    private async Task<int> UninstallAsync(CliArguments cli, string command, CancellationToken ct)
    {
        const string subject = "Microsoft Office";
        if (services.Provisioning is not { } provisioning)
            return Unavailable(cli, command, subject);

        // Lido antes de remover: é o que a saída mostra como alvo.
        List<CliItem> items = [.. (provisioning.DetectOffice()?.Products ?? []).Select(product => new CliItem(
            "check", "office", product.ProductId, product.ProductId, product.Version, null, "detected",
            $"{product.Architecture} bits, {product.Language}"
            + (product.ExcludedApps.Count > 0 ? $", sem {string.Join(", ", product.ExcludedApps)}" : "")))];

        OperationResult result;
        using (var progress = context.ProgressFor(cli, subject))
            result = await provisioning.UninstallOfficeAsync(cli.Has("aggressive"), progress, ct);
        return result.IsSuccess
            ? context.Emit(cli, command, ExitCodes.Success, "Succeeded", result.Message!, items)
            : context.EmitOperation(cli, command, subject, result);
    }

    private async Task<int> OdtAsync(CliArguments cli, string command, CancellationToken ct)
    {
        const string subject = OdtProvisioner.PackageId;
        if (services.Provisioning is not { } provisioning)
            return Unavailable(cli, command, subject);

        OdtInstallation? odt;
        if (cli.Subcommand == "odt install")
        {
            OperationResult<OdtInstallation> provisioned;
            using (var progress = context.ProgressFor(cli, subject))
                provisioned = await provisioning.ProvisionOdtAsync(progress, ct);
            if (provisioned.Value is null)
                return context.EmitOperation(cli, command, subject,
                    OperationResult.Fail(provisioned.ErrorCode, provisioned.Message ?? "Office Deployment Tool indisponível."));
            odt = provisioned.Value;
        }
        else
        {
            odt = provisioning.LocateOdt();
        }

        var message = odt is null
            ? "Office Deployment Tool não encontrado. Use 'winprovision office odt install'."
            : $"Office Deployment Tool disponível em '{odt.SetupPath}' (origem: {(cli.Has("json") ? odt.Origin.ToString() : OriginName(odt.Origin))}).";
        var item = new CliItem("check", "office", subject, "Office Deployment Tool", null, null,
            odt is null ? "missing" : "available", odt?.SetupPath);
        return context.Emit(cli, command, ExitCodes.Success, "Succeeded", message, [item]);
    }

    private static string OriginName(OdtOrigin origin) => origin switch
    {
        OdtOrigin.WinGet => "pacote do WinGet",
        OdtOrigin.Tools => "pasta Tools",
        _ => "download oficial da Microsoft",
    };

    private int Unavailable(CliArguments cli, string command, string subject) => context.EmitOperation(cli, command, subject,
        OperationResult.Fail(OperationErrorCode.NotSupported, "O motor do Office não está disponível."));
}
