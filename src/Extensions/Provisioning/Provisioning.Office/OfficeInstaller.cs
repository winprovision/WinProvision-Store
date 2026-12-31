using WinProvision.Contracts.Download;
using WinProvision.Contracts.Operations;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;

namespace WinProvision.Providers.Provisioning.Office;

/// <summary>A product offered by default, with the update channel ODT expects for it.</summary>
public sealed record OfficeProductPreset(string ProductId, string DisplayName, string DefaultChannel);

/// <summary>
/// Official ODT product IDs, application IDs and languages offered by the front ends. Other product IDs are still accepted.
/// </summary>
public static class OfficeCatalog
{
    public static IReadOnlyList<OfficeProductPreset> Products { get; } =
    [
        new("O365ProPlusRetail", "Microsoft 365 Apps para empresas", "Current"),
        new("ProPlus2024Volume", "Office LTSC Professional Plus 2024", "PerpetualVL2024"),
        new("ProPlus2021Volume", "Office LTSC Professional Plus 2021", "PerpetualVL2021"),
        new("HomeBusiness2024Retail", "Office Home & Business 2024", "Current"),
        new("VisioPro2024Volume", "Visio LTSC Professional 2024", "PerpetualVL2024"),
        new("ProjectPro2024Volume", "Project Professional 2024", "PerpetualVL2024"),
    ];

    public static IReadOnlyList<string> Apps { get; } =
        ["Word", "Excel", "PowerPoint", "Outlook", "OneNote", "Access", "Publisher", "Teams", "OneDrive"];

    public static IReadOnlyList<string> Languages { get; } = ["pt-br", "en-us", "MatchOS"];

    public static string DefaultChannel(string productId) =>
        Products.FirstOrDefault(p => string.Equals(p.ProductId, productId, StringComparison.OrdinalIgnoreCase))?.DefaultChannel
        ?? "Current";

    /// <summary>Returns the catalog spelling of <paramref name="value"/>, or the value itself when it is not listed.</summary>
    public static string Canonical(IReadOnlyList<string> known, string value) =>
        known.FirstOrDefault(k => string.Equals(k, value, StringComparison.OrdinalIgnoreCase)) ?? value;
}

/// <summary>
/// The Office Deployment Tool self-extractor. <see cref="Sha256"/> is mandatory: the executable is run with elevation,
/// so the download is verified before it is ever executed.
/// </summary>
public sealed record OfficeDeploymentToolSource(Uri Url, string Sha256);

/// <summary>
/// Runs Office silently through ODT: downloads the verified ODT, extracts it, and runs <c>setup.exe /configure</c>
/// (install) or <c>setup.exe /download</c> (offline cache). The ODT and its configuration live in a fresh temp directory that
/// is removed in all cases; only the cache requested by <see cref="DownloadAsync"/> stays on disk.
/// </summary>
public sealed class OfficeInstaller(
    IDownloadService downloads,
    IProcessRunner processRunner,
    string? workRootDirectory = null,
    IElevationService? elevation = null,
    IOdtProvisioner? provisioner = null)
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromHours(2);
    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromMinutes(5);

    private readonly IDownloadService _downloads = downloads ?? throw new ArgumentNullException(nameof(downloads));
    private readonly IProcessRunner _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    private readonly string _workRoot = workRootDirectory ?? Path.GetTempPath();

    public Task<OperationResult> InstallAsync(
        OfficeDeploymentToolSource? tool,
        OfficeDeploymentPlan plan,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunPlanAsync(tool, plan, cacheDirectory: null, progress, cancellationToken);

    /// <summary>Instala a partir de um <c>configuration.xml</c> pronto.</summary>
    public Task<OperationResult> InstallFromConfigAsync(
        OfficeDeploymentToolSource? tool,
        string configurationPath,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var config = OfficeConfigurationBuilder.Load(configurationPath);
        return config.Value is null
            ? Task.FromResult(OperationResult.Fail(config.ErrorCode, config.Message!))
            : RunAsync(tool, config.Value, cacheDirectory: null, progress, cancellationToken);
    }

    /// <summary>Baixa os arquivos descritos por um XML pronto; <paramref name="outputDirectory"/> substitui o <c>SourcePath</c> dele.</summary>
    public async Task<OperationResult> DownloadFromConfigAsync(
        OfficeDeploymentToolSource? tool,
        string configurationPath,
        string? outputDirectory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (outputDirectory is not null && !Path.IsPathFullyQualified(outputDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "A pasta de saída deve ser um caminho absoluto.");

        var config = OfficeConfigurationBuilder.Load(configurationPath, outputDirectory, requireSourcePath: true);
        if (config.Value is null)
            return OperationResult.Fail(config.ErrorCode, config.Message!);

        var target = System.Xml.Linq.XDocument.Parse(config.Value).Root!.Element("Add")!.Attribute("SourcePath")!.Value;
        return await RunAsync(tool, config.Value, target, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Downloads the Office installation files into <paramref name="outputDirectory"/> without installing.</summary>
    public async Task<OperationResult> DownloadAsync(
        OfficeDeploymentToolSource? tool,
        OfficeDeploymentPlan plan,
        string outputDirectory,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory) || !Path.IsPathFullyQualified(outputDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "A pasta de saída deve ser um caminho absoluto.");

        return await RunPlanAsync(tool, plan, outputDirectory, progress, cancellationToken).ConfigureAwait(false);
    }

    private Task<OperationResult> RunPlanAsync(
        OfficeDeploymentToolSource? tool,
        OfficeDeploymentPlan plan,
        string? cacheDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var config = OfficeConfigurationBuilder.Build(plan, cacheDirectory);
        return config.Value is null
            ? Task.FromResult(OperationResult.Fail(config.ErrorCode, config.Message ?? "Configuração do Office inválida."))
            : RunAsync(tool, config.Value, cacheDirectory, progress, cancellationToken);
    }

    private async Task<OperationResult> RunAsync(
        OfficeDeploymentToolSource? tool,
        string configurationXml,
        string? cacheDirectory,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (tool is null && provisioner is null)
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable,
                "Office Deployment Tool não informado: use --odt-url e --odt-sha256.");
        if (tool is not null && (tool.Url is null || !tool.Url.IsAbsoluteUri || tool.Url.Scheme != Uri.UriSchemeHttps))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "O ODT deve ser baixado por HTTPS.");
        if (tool is not null && !IsSha256(tool.Sha256))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "SHA-256 do ODT ausente ou inválido.");

        var workDir = Path.Combine(_workRoot, "WinProvision-ODT-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDir);
            if (cacheDirectory is not null)
            {
                try
                {
                    Directory.CreateDirectory(cacheDirectory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return OperationResult.Fail(OperationErrorCode.Unknown, $"Não foi possível criar a pasta '{cacheDirectory}': {ex.Message}");
                }
            }

            var configPath = Path.Combine(workDir, "configuration.xml");
            await File.WriteAllTextAsync(configPath, configurationXml, cancellationToken).ConfigureAwait(false);

            var setupPath = await ResolveSetupAsync(tool, workDir, progress, cancellationToken).ConfigureAwait(false);
            if (setupPath.Value is null)
                return OperationResult.Fail(setupPath.ErrorCode, setupPath.Message ?? "Office Deployment Tool indisponível.");

            var downloading = cacheDirectory is not null;
            progress?.Report(downloading
                ? new OperationProgress("office-cache", Message: "Baixando os arquivos do Office.")
                : new OperationProgress("office-install", Message: "Instalando o Office (silencioso)."));
            var setup = await RunElevatedAsync(
                    setupPath.Value, [downloading ? "/download" : "/configure", configPath], InstallTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (setup.Value is null)
                return OperationResult.Fail(setup.ErrorCode, setup.Message ?? "Elevação exigida.");
            if (setup.Value.TimedOut || setup.Value.ExitCode != 0)
                return Native(setup.Value, downloading
                    ? "O ODT retornou erro durante o download do Office."
                    : "O ODT retornou erro durante a instalação do Office.");

            return OperationResult.Ok(downloading ? $"Arquivos do Office baixados em '{cacheDirectory}'." : "Office instalado.");
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    /// <summary>Com origem explícita: baixa, confere o SHA-256 e extrai. Sem ela: usa o ODT localizado ou instalado.</summary>
    private async Task<OperationResult<string>> ResolveSetupAsync(
        OfficeDeploymentToolSource? tool, string workDir, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        if (tool is null)
        {
            var provisioned = await provisioner!.ProvisionAsync(progress, cancellationToken).ConfigureAwait(false);
            return provisioned.Value is { } odt
                ? OperationResults.Ok(odt.SetupPath)
                : OperationResults.Fail<string>(provisioned.ErrorCode, provisioned.Message ?? "Office Deployment Tool indisponível.");
        }

        var odtExe = Path.Combine(workDir, "officedeploymenttool.exe");
        var extractDir = Path.Combine(workDir, "odt");

        progress?.Report(new OperationProgress("office-download", Message: "Baixando o Office Deployment Tool."));
        var download = await _downloads.DownloadAsync(
                new DownloadRequest(tool.Url, odtExe, tool.Sha256.ToLowerInvariant()), progress, cancellationToken)
            .ConfigureAwait(false);
        if (!download.IsSuccess)
            return OperationResults.Fail<string>(download.ErrorCode, download.Message ?? "Falha ao baixar o ODT.");

        progress?.Report(new OperationProgress("office-extract", Message: "Extraindo o ODT."));
        var extract = await RunElevatedAsync(odtExe, [$"/extract:{extractDir}", "/quiet"], ExtractTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (extract.Value is null)
            return OperationResults.Fail<string>(extract.ErrorCode, extract.Message ?? "Elevação exigida.");
        if (extract.Value.TimedOut || extract.Value.ExitCode != 0)
        {
            var failure = Native(extract.Value, "Falha ao extrair o ODT.");
            return OperationResults.Fail<string>(failure.ErrorCode, failure.Message!);
        }

        return OperationResults.Ok(Path.Combine(extractDir, "setup.exe"));
    }

    private async Task<OperationResult<ProcessRunResult>> RunElevatedAsync(
        string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (elevation is not null)
        {
            var prepared = await elevation.PrepareAsync(fileName, arguments, cancellationToken).ConfigureAwait(false);
            if (prepared.Value is null)
                return OperationResults.Fail<ProcessRunResult>(prepared.ErrorCode, prepared.Message ?? "Elevação exigida.");
            (fileName, arguments) = (prepared.Value.FileName, prepared.Value.Arguments);
        }

        var run = await _processRunner
            .RunAsync(new ProcessRunOptions(fileName, arguments, Timeout: timeout), cancellationToken)
            .ConfigureAwait(false);
        return ElevatorCommandLine.IsRefusal(fileName, run.ExitCode)
            ? OperationResults.Fail<ProcessRunResult>(OperationErrorCode.ElevationRequired, "a permissão de administrador não foi concedida.")
            : OperationResults.Ok(run);
    }

    private static OperationResult Native(ProcessRunResult run, string message) =>
        run.TimedOut
            ? OperationResult.Fail(OperationErrorCode.Timeout, message)
            : OperationResult.Fail(OperationErrorCode.ProcessNonZeroExit, $"{message} (código {run.ExitCode}).", run.ExitCode);

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: the temp directory is uniquely named and lives under the system temp root.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

