using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Constrói o <c>boot.wim</c> do modo autônomo a partir do <c>winpe.wim</c> do Windows ADK:
/// monta com DISM, instala componentes opcionais em ordem de dependências com pacotes de idioma
/// (<c>en-us</c> e <c>pt-br</c>), aplica locale/teclado/fuso, scratch space, drivers opcionais,
/// copia <c>winpe-agent.exe</c>, <c>aria2</c> verificado pelo pin e <c>startnet.cmd</c>, e desmonta
/// com <c>/Commit</c>. Em qualquer falha ou cancelamento executa <c>/Discard</c>.
/// </summary>
/// <remarks>
/// Exige processo já elevado: se executado como usuário padrão, retorna erro de elevação sem tentar elevar.
/// Os processos DISM não recebem o token de cancelamento para evitar corromper o estado de montagem;
/// o cancelamento é verificado entre etapas e dispara <c>/Discard</c>.
/// </remarks>
public sealed class WinPeBootImageBuilder : IWinPeBootImageBuilder
{
    public const string WorkMarkerFileName = ".winprovision-winpe-work";
    public const string Aria2ToolName = "aria2";
    public const string Aria2PinKey = "aria2/win-x64";

    private static readonly TimeSpan DismTimeout = TimeSpan.FromMinutes(20);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly IProcessRunner _runner;
    private readonly IExecutionEnvironment _executionEnvironment;
    private readonly IToolLocator _toolLocator;
    private readonly IWinPeBuildFileSystem _fileSystem;
    private readonly string _expectedAria2Sha256;

    public WinPeBootImageBuilder(
        IProcessRunner runner,
        IExecutionEnvironment executionEnvironment,
        IToolLocator toolLocator,
        IWinPeBuildFileSystem? fileSystem = null,
        string? expectedAria2Sha256 = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _executionEnvironment = executionEnvironment ?? throw new ArgumentNullException(nameof(executionEnvironment));
        _toolLocator = toolLocator ?? throw new ArgumentNullException(nameof(toolLocator));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        _expectedAria2Sha256 = string.IsNullOrWhiteSpace(expectedAria2Sha256)
            ? ToolPins.Official[Aria2PinKey]
            : expectedAria2Sha256.Trim();
    }

    public async Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsAsync(
        WinPeEnvironmentStatus environment,
        string workDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (EnsureElevated<IReadOnlyList<string>>() is { } elevationError)
            return elevationError;

        var dism = environment.DeploymentTools.Path;
        if (!environment.IsReady || string.IsNullOrWhiteSpace(dism) || !_fileSystem.FileExists(dism))
            return Fail<IReadOnlyList<string>>(OperationErrorCode.ProviderUnavailable, environment.Message ?? "O ambiente ADK/WinPE não está pronto (dism.exe ausente).");

        if (string.IsNullOrWhiteSpace(workDirectory) || !Path.IsPathFullyQualified(workDirectory))
            return Fail<IReadOnlyList<string>>(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de trabalho.");

        var normalizedWork = NormalizeDirectoryPath(workDirectory);
        if (_fileSystem.IsReparsePoint(normalizedWork))
        {
            return Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"A pasta de trabalho '{normalizedWork}' é uma junção ou link simbólico (reparse point) e foi recusada por segurança.");
        }

        if (!_fileSystem.DirectoryExists(normalizedWork))
            return OperationResults.Ok<IReadOnlyList<string>>([]);

        if (!_fileSystem.FileExists(Path.Combine(normalizedWork, WorkMarkerFileName)))
        {
            return Fail<IReadOnlyList<string>>(
                OperationErrorCode.InvalidArgument,
                $"A pasta '{normalizedWork}' não possui o marcador do WinProvision ('{WorkMarkerFileName}'); nenhuma montagem será tocada.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await CleanupOrphanMountsCoreAsync(dism, normalizedWork).ConfigureAwait(false);
    }

    public async Task<OperationResult<WinPeBootImageBuildResult>> BuildAsync(
        WinPeBootImageBuildRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Environment);
        ArgumentNullException.ThrowIfNull(request.Config);

        // 1. Exige elevação: nunca tenta elevar automaticamente aqui.
        if (EnsureElevated<WinPeBootImageBuildResult>() is { } elevationError)
            return elevationError;

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Validação do ADK e da configuração.
        var env = request.Environment;
        var dism = env.DeploymentTools.Path;
        var baseWinPeWim = env.WinPeAddon.Path;
        if (!env.IsReady
            || string.IsNullOrWhiteSpace(env.KitsRoot)
            || string.IsNullOrWhiteSpace(dism)
            || string.IsNullOrWhiteSpace(baseWinPeWim))
        {
            return Fail<WinPeBootImageBuildResult>(
                OperationErrorCode.ProviderUnavailable,
                env.Message ?? "O ambiente Windows ADK / WinPE não está pronto.");
        }

        if (!_fileSystem.FileExists(dism))
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.ProviderUnavailable, $"dism.exe não encontrado em '{dism}'.");
        if (!_fileSystem.FileExists(baseWinPeWim))
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.ProviderUnavailable, $"winpe.wim não encontrado em '{baseWinPeWim}'.");

        var validation = WinPeConfigValidator.Validate(request.Config);
        if (!validation.IsValid)
        {
            var summary = string.Join("; ", validation.Errors.Select(e => $"[{e.Code}] {e.Message}"));
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, $"Configuração WinPE inválida: {summary}");
        }

        if (string.IsNullOrWhiteSpace(request.WorkDirectory) || !Path.IsPathFullyQualified(request.WorkDirectory))
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de trabalho.");

        var workDir = NormalizeDirectoryPath(request.WorkDirectory);
        if (IsDriveRoot(workDir))
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, $"A pasta de trabalho não pode ser a raiz de uma unidade ('{workDir}').");

        if (string.IsNullOrWhiteSpace(request.OutputBootWimPath)
            || !Path.IsPathFullyQualified(request.OutputBootWimPath)
            || !request.OutputBootWimPath.EndsWith(".wim", StringComparison.OrdinalIgnoreCase))
        {
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto terminado em '.wim' para o boot.wim de saída.");
        }

        var outputBootWimPath = Path.GetFullPath(request.OutputBootWimPath);

        if (string.IsNullOrWhiteSpace(request.PeAgentExecutablePath)
            || !Path.IsPathFullyQualified(request.PeAgentExecutablePath)
            || !_fileSystem.FileExists(request.PeAgentExecutablePath))
        {
            return Fail<WinPeBootImageBuildResult>(
                OperationErrorCode.PackageNotFound,
                $"Executável winpe-agent.exe não encontrado em '{request.PeAgentExecutablePath}'.");
        }

        var driverDirs = new List<string>();
        if (request.Config.WinPe.InjectDriversIntoBootWim && request.DriverDirectories is { Count: > 0 })
        {
            foreach (var rawDir in request.DriverDirectories)
            {
                if (string.IsNullOrWhiteSpace(rawDir) || !Path.IsPathFullyQualified(rawDir) || !_fileSystem.DirectoryExists(rawDir))
                {
                    return Fail<WinPeBootImageBuildResult>(
                        OperationErrorCode.InvalidArgument,
                        $"Diretório de drivers não encontrado: '{rawDir}'.");
                }

                driverDirs.Add(NormalizeDirectoryPath(rawDir));
            }
        }

        // 3. Resolver componentes opcionais em ordem de dependências e conferir presença no ADK.
        var ocsResolution = WinPeOptionalComponentsCatalog.ResolveInstallOrder(request.Config.WinPe.OptionalComponents);
        if (!ocsResolution.IsSuccess || ocsResolution.Value is null)
        {
            return Fail<WinPeBootImageBuildResult>(
                ocsResolution.ErrorCode,
                ocsResolution.Message ?? "Falha ao resolver dependências dos componentes opcionais.");
        }

        var orderedOcs = ocsResolution.Value;
        var ocsDir = Path.Combine(
            env.KitsRoot,
            "Assessment and Deployment Kit",
            "Windows Preinstallation Environment",
            "amd64",
            "WinPE_OCs");

        foreach (var oc in orderedOcs)
        {
            var cabPath = Path.Combine(ocsDir, oc.CabFileName);
            if (!_fileSystem.FileExists(cabPath))
            {
                return Fail<WinPeBootImageBuildResult>(
                    OperationErrorCode.ProviderUnavailable,
                    $"Pacote opcional '{oc.Id}' não encontrado no ADK em '{cabPath}'.");
            }
        }

        // 4. Resolver e validar aria2 contra o pin oficial.
        var aria2Resolution = await ResolveAndVerifyAria2Async(cancellationToken).ConfigureAwait(false);
        if (!aria2Resolution.IsSuccess || aria2Resolution.Value is null)
            return Fail<WinPeBootImageBuildResult>(aria2Resolution.ErrorCode, aria2Resolution.Message!);

        var verifiedAria2 = aria2Resolution.Value;

        // 5. Validar pasta de trabalho com marcador próprio (nunca apagar pasta que não criamos nem seguir reparse point).
        if (_fileSystem.IsReparsePoint(workDir))
        {
            return Fail<WinPeBootImageBuildResult>(
                OperationErrorCode.InvalidArgument,
                $"A pasta de trabalho '{workDir}' é uma junção ou link simbólico (reparse point) e foi recusada por segurança.");
        }

        if (_fileSystem.FileExists(workDir))
            return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, $"O caminho de trabalho '{workDir}' já existe como arquivo.");

        var markerPath = Path.Combine(workDir, WorkMarkerFileName);
        var cleanedOrphans = new List<string>();
        if (_fileSystem.DirectoryExists(workDir))
        {
            var hasMarker = _fileSystem.FileExists(markerPath);
            if (!_fileSystem.IsDirectoryEmpty(workDir) && !hasMarker)
            {
                return Fail<WinPeBootImageBuildResult>(
                    OperationErrorCode.InvalidArgument,
                    $"A pasta de trabalho '{workDir}' não está vazia e não possui o marcador do WinProvision. Escolha uma pasta vazia.");
            }

            if (hasMarker)
            {
                progress?.Report(new OperationProgress("winpe.cleanup", 2, "Verificando montagens órfãs anteriores..."));
                var cleanup = await CleanupOrphanMountsCoreAsync(dism, workDir).ConfigureAwait(false);
                if (!cleanup.IsSuccess)
                    return Fail<WinPeBootImageBuildResult>(cleanup.ErrorCode, cleanup.Message!, cleanup.NativeExitCode);
                if (cleanup.Value is not null)
                    cleanedOrphans.AddRange(cleanup.Value);
            }
        }
        else
        {
            _fileSystem.CreateDirectory(workDir);
        }

        await _fileSystem.WriteAllTextAsync(markerPath, "WinProvision WinPE Work Directory\n", Utf8NoBom, cancellationToken)
            .ConfigureAwait(false);

        var mountDir = Path.Combine(workDir, "mount");
        if (_fileSystem.IsReparsePoint(mountDir))
        {
            return Fail<WinPeBootImageBuildResult>(
                OperationErrorCode.InvalidArgument,
                $"A pasta de montagem '{mountDir}' é uma junção ou link simbólico (reparse point) e foi recusada por segurança.");
        }

        if (_fileSystem.DirectoryExists(mountDir) && !_fileSystem.IsDirectoryEmpty(mountDir))
        {
            return Fail<WinPeBootImageBuildResult>(
                OperationErrorCode.InvalidArgument,
                $"A pasta de montagem '{mountDir}' ainda não está vazia após a limpeza de montagens órfãs.");
        }

        // 6. Copiar winpe.wim (ou template cacheado) para a pasta de trabalho.
        var workBootWim = Path.Combine(workDir, "boot.wim");
        var warnings = new List<string>();
        var installedComponents = new List<string>();
        var installedLanguagePackages = new List<string>();
        var usedTemplateCache = false;
        string? templateCachePath = null;

        var ptBrLp = Path.Combine(ocsDir, "pt-br", "lp.cab");
        var willInstallPtBr = request.Config.WinPe.IncludePortugueseLangPack && _fileSystem.FileExists(ptBrLp);
        if (request.Config.WinPe.IncludePortugueseLangPack && !willInstallPtBr)
        {
            warnings.Add($"Pacote de idioma '{ptBrLp}' não encontrado no ADK; mantendo idioma base en-us.");
        }

        if (!string.IsNullOrWhiteSpace(request.TemplateCacheDirectory))
        {
            if (!Path.IsPathFullyQualified(request.TemplateCacheDirectory))
                return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, "O diretório de cache de template deve ser um caminho absoluto.");

            var normalizedCacheDir = NormalizeDirectoryPath(request.TemplateCacheDirectory);
            if (_fileSystem.IsReparsePoint(normalizedCacheDir))
                return Fail<WinPeBootImageBuildResult>(OperationErrorCode.InvalidArgument, $"O diretório de cache de template '{normalizedCacheDir}' é um reparse point e foi recusado por segurança.");

            cancellationToken.ThrowIfCancellationRequested();
            var baseWinPeWimSha256 = await _fileSystem.ComputeSha256HexAsync(baseWinPeWim, cancellationToken).ConfigureAwait(false);
            var cacheKey = ComputeTemplateCacheKey(
                env.WinPeAddon.Version ?? env.RequiredVersion,
                orderedOcs,
                willInstallPtBr,
                request.Config.Locale,
                request.Config.WinPe.ScratchSpaceMb,
                baseWinPeWimSha256);
            templateCachePath = Path.Combine(normalizedCacheDir, $"winpe-template-{cacheKey}.wim");
        }

        progress?.Report(new OperationProgress("winpe.copy", 5, "Copiando imagem base do WinPE para a pasta de trabalho..."));
        cancellationToken.ThrowIfCancellationRequested();

        if (templateCachePath is not null && _fileSystem.FileExists(templateCachePath))
        {
            await _fileSystem.CopyFileAsync(templateCachePath, workBootWim, overwrite: true, cancellationToken).ConfigureAwait(false);
            usedTemplateCache = true;
            installedComponents.AddRange(orderedOcs.Select(o => o.Id));
        }
        else
        {
            await _fileSystem.CopyFileAsync(baseWinPeWim, workBootWim, overwrite: true, cancellationToken).ConfigureAwait(false);
        }

        _fileSystem.CreateDirectory(mountDir);

        var mountAttempted = false;
        var committed = false;

        try
        {
            // 7. Montar com DISM.
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("winpe.mount", 12, "Montando boot.wim com DISM..."));
            mountAttempted = true;
            var mountResult = await RunDismAsync(
                dism,
                ["/English", "/Mount-Image", $"/ImageFile:{workBootWim}", "/Index:1", $"/MountDir:{mountDir}"])
                .ConfigureAwait(false);
            if (!mountResult.IsSuccess && usedTemplateCache && templateCachePath is not null)
            {
                // Template em cache pode estar corrompido: descarta sobras, apaga o template e refaz uma vez do winpe.wim original.
                var discardStale = await RunDismAsync(
                    dism,
                    ["/English", "/Unmount-Image", $"/MountDir:{mountDir}", "/Discard"])
                    .ConfigureAwait(false);
                if (!discardStale.IsSuccess)
                    AppLog.Warn($"Não foi possível descartar a montagem parcial do template em '{mountDir}': {discardStale.Message}");

                mountAttempted = false;
                TryDeleteFile(templateCachePath);
                usedTemplateCache = false;
                installedComponents.Clear();
                installedLanguagePackages.Clear();

                warnings.Add($"O template em cache '{templateCachePath}' falhou ao montar ({mountResult.Message}); o cache foi descartado e a imagem será reconstruída a partir do winpe.wim original.");

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.copy", 5, "Copiando imagem base do WinPE para a pasta de trabalho..."));
                await _fileSystem.CopyFileAsync(baseWinPeWim, workBootWim, overwrite: true, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.mount", 12, "Montando boot.wim com DISM..."));
                mountAttempted = true;
                mountResult = await RunDismAsync(
                    dism,
                    ["/English", "/Mount-Image", $"/ImageFile:{workBootWim}", "/Index:1", $"/MountDir:{mountDir}"])
                    .ConfigureAwait(false);
            }

            if (!mountResult.IsSuccess)
                return Fail<WinPeBootImageBuildResult>(mountResult.ErrorCode, mountResult.Message!, mountResult.NativeExitCode);

            if (!usedTemplateCache)
            {
                // 8. Pacote de idioma base pt-BR (quando solicitado e disponível).
                var ptBrInstalled = false;
                if (willInstallPtBr)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new OperationProgress("winpe.lang", 20, "Instalando pacote de idioma pt-BR..."));
                    var lpResult = await RunDismAsync(
                        dism,
                        ["/English", $"/Image:{mountDir}", "/Add-Package", $"/PackagePath:{ptBrLp}"])
                        .ConfigureAwait(false);
                    if (!lpResult.IsSuccess)
                        return Fail<WinPeBootImageBuildResult>(lpResult.ErrorCode, lpResult.Message!, lpResult.NativeExitCode);

                    ptBrInstalled = true;
                    installedLanguagePackages.Add(@"pt-br\lp.cab");
                }

                // 9. Componentes opcionais na ordem exata de dependências + pacotes de idioma (en-us e pt-br).
                for (var i = 0; i < orderedOcs.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var oc = orderedOcs[i];
                    var pct = 25 + (int)((i + 1) * 35.0 / Math.Max(1, orderedOcs.Count));
                    progress?.Report(new OperationProgress("winpe.ocs", pct, $"Adicionando componente {oc.Id}..."));

                    var baseCab = Path.Combine(ocsDir, oc.CabFileName);
                    var addBase = await RunDismAsync(
                        dism,
                        ["/English", $"/Image:{mountDir}", "/Add-Package", $"/PackagePath:{baseCab}"])
                        .ConfigureAwait(false);
                    if (!addBase.IsSuccess)
                        return Fail<WinPeBootImageBuildResult>(addBase.ErrorCode, addBase.Message!, addBase.NativeExitCode);

                    installedComponents.Add(oc.Id);

                    var enUsCab = Path.Combine(ocsDir, "en-us", $"{oc.Id}_en-us.cab");
                    if (_fileSystem.FileExists(enUsCab))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var addEnUs = await RunDismAsync(
                            dism,
                            ["/English", $"/Image:{mountDir}", "/Add-Package", $"/PackagePath:{enUsCab}"])
                            .ConfigureAwait(false);
                        if (!addEnUs.IsSuccess)
                            return Fail<WinPeBootImageBuildResult>(addEnUs.ErrorCode, addEnUs.Message!, addEnUs.NativeExitCode);

                        installedLanguagePackages.Add($@"en-us\{oc.Id}_en-us.cab");
                    }

                    if (ptBrInstalled)
                    {
                        var ptBrCab = Path.Combine(ocsDir, "pt-br", $"{oc.Id}_pt-br.cab");
                        if (_fileSystem.FileExists(ptBrCab))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var addPtBr = await RunDismAsync(
                                dism,
                                ["/English", $"/Image:{mountDir}", "/Add-Package", $"/PackagePath:{ptBrCab}"])
                                .ConfigureAwait(false);
                            if (!addPtBr.IsSuccess)
                                return Fail<WinPeBootImageBuildResult>(addPtBr.ErrorCode, addPtBr.Message!, addPtBr.NativeExitCode);

                            installedLanguagePackages.Add($@"pt-br\{oc.Id}_pt-br.cab");
                        }
                    }
                }

                // 10. Locale, teclado e fuso horário.
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.locale", 65, "Configurando idioma, teclado e fuso horário..."));
                var localeResult = await ApplyLocaleAndTimeZoneAsync(dism, mountDir, request.Config.Locale, ptBrInstalled)
                    .ConfigureAwait(false);
                if (!localeResult.IsSuccess)
                    return Fail<WinPeBootImageBuildResult>(localeResult.ErrorCode, localeResult.Message!, localeResult.NativeExitCode);

                // 11. Scratch space.
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.scratch", 70, $"Configurando scratch space ({request.Config.WinPe.ScratchSpaceMb} MB)..."));
                var scratchResult = await RunDismAsync(
                    dism,
                    ["/English", $"/Image:{mountDir}", $"/Set-ScratchSpace:{request.Config.WinPe.ScratchSpaceMb}"])
                    .ConfigureAwait(false);
                if (!scratchResult.IsSuccess)
                    return Fail<WinPeBootImageBuildResult>(scratchResult.ErrorCode, scratchResult.Message!, scratchResult.NativeExitCode);
            }

            // 12. Drivers opcionais.
            if (driverDirs.Count > 0)
            {
                progress?.Report(new OperationProgress("winpe.drivers", 75, "Injetando drivers opcionais no boot.wim..."));
                foreach (var driverDir in driverDirs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_fileSystem.EnumerateFiles(driverDir, recursive: true)
                            .Any(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)))
                    {
                        warnings.Add("A pasta de drivers não tem nenhum arquivo .inf; nenhum driver foi incluído no boot.wim.");
                        continue;
                    }

                    var drvResult = await RunDismAsync(
                        dism,
                        ["/English", $"/Image:{mountDir}", "/Add-Driver", $"/Driver:{driverDir}", "/Recurse"])
                        .ConfigureAwait(false);
                    if (drvResult.IsSuccess)
                        continue;

                    // Só a recusa do DISM é tolerada: no tempo esgotado ele foi interrompido no meio e a imagem não é confiável.
                    if (drvResult.ErrorCode != OperationErrorCode.ProcessNonZeroExit)
                        return Fail<WinPeBootImageBuildResult>(drvResult.ErrorCode, drvResult.Message!, drvResult.NativeExitCode);

                    AppLog.Warn($"Falha ao incluir drivers no boot.wim: {drvResult.Message}");
                    warnings.Add($"Um ou mais drivers não foram incluídos no boot.wim. {SummarizeDriverFailure(drvResult.Message!, driverDir)}");
                }
            }

            // 13. Copiar winpe-agent.exe, aria2 verificado e startnet.cmd.
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("winpe.inject", 80, "Copiando winpe-agent.exe, aria2 e startnet.cmd..."));
            await CopyAgentToolsAndStartNetAsync(
                mountDir,
                request.PeAgentExecutablePath,
                verifiedAria2,
                request.Config,
                orderedOcs,
                cancellationToken).ConfigureAwait(false);

            // 14. Desmontar com /Commit.
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("winpe.commit", 88, "Gravando alterações no boot.wim (/Commit)..."));
            var commitResult = await RunDismAsync(
                dism,
                ["/English", "/Unmount-Image", $"/MountDir:{mountDir}", "/Commit"])
                .ConfigureAwait(false);
            if (!commitResult.IsSuccess)
                return Fail<WinPeBootImageBuildResult>(commitResult.ErrorCode, commitResult.Message!, commitResult.NativeExitCode);

            committed = true;
        }
        finally
        {
            if (mountAttempted && !committed)
            {
                var discard = await RunDismAsync(
                    dism,
                    ["/English", "/Unmount-Image", $"/MountDir:{mountDir}", "/Discard"])
                    .ConfigureAwait(false);
                if (!discard.IsSuccess)
                    AppLog.Warn($"Não foi possível descartar a montagem em '{mountDir}': {discard.Message}");
            }
        }

        // 15. Compactar opcionalmente com /Export-Image.
        var compacted = false;
        if (request.Config.WinPe.ExportCompactBootWim)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress("winpe.compact", 93, "Compactando boot.wim com DISM /Export-Image..."));
            var compactPath = Path.Combine(workDir, "boot.compact.wim");
            if (_fileSystem.FileExists(compactPath))
                _fileSystem.DeleteFile(compactPath);

            var exportResult = await RunDismAsync(
                dism,
                [
                    "/English",
                    "/Export-Image",
                    $"/SourceImageFile:{workBootWim}",
                    "/SourceIndex:1",
                    $"/DestinationImageFile:{compactPath}",
                    "/Compress:max",
                ]).ConfigureAwait(false);
            if (!exportResult.IsSuccess)
            {
                if (_fileSystem.FileExists(compactPath))
                    TryDeleteFile(compactPath);
                return Fail<WinPeBootImageBuildResult>(exportResult.ErrorCode, exportResult.Message!, exportResult.NativeExitCode);
            }

            _fileSystem.MoveFile(compactPath, workBootWim, overwrite: true);
            compacted = true;
        }

        // 16. Salvar no cache de template se habilitado, ainda não existente e sem drivers específicos.
        if (templateCachePath is not null && !usedTemplateCache && driverDirs.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cacheTmpPath = $"{templateCachePath}.tmp";
            try
            {
                var cacheDir = Path.GetDirectoryName(templateCachePath);
                if (!string.IsNullOrEmpty(cacheDir))
                    _fileSystem.CreateDirectory(cacheDir);
                if (_fileSystem.FileExists(cacheTmpPath))
                    _fileSystem.DeleteFile(cacheTmpPath);

                await _fileSystem.CopyFileAsync(workBootWim, cacheTmpPath, overwrite: true, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                _fileSystem.MoveFile(cacheTmpPath, templateCachePath, overwrite: true);
            }
            catch (OperationCanceledException)
            {
                if (_fileSystem.FileExists(cacheTmpPath))
                    TryDeleteFile(cacheTmpPath);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_fileSystem.FileExists(cacheTmpPath))
                    TryDeleteFile(cacheTmpPath);
                AppLog.Warn($"Não foi possível gravar o cache de template em '{templateCachePath}': {ex.Message}");
                warnings.Add($"Não foi possível gravar o cache de template em '{templateCachePath}': {ex.Message}");
            }
            catch
            {
                if (_fileSystem.FileExists(cacheTmpPath))
                    TryDeleteFile(cacheTmpPath);
                throw;
            }
        }

        // 17. Copiar para o caminho final solicitado (se diferente do arquivo de trabalho).
        if (!string.Equals(workBootWim, outputBootWimPath, StringComparison.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _fileSystem.CopyFileAsync(workBootWim, outputBootWimPath, overwrite: true, cancellationToken).ConfigureAwait(false);
        }

        var sizeBytes = _fileSystem.FileExists(outputBootWimPath) ? _fileSystem.GetFileLength(outputBootWimPath) : 0;
        progress?.Report(new OperationProgress("winpe.done", 100, "boot.wim construído com sucesso."));

        return OperationResults.Ok(new WinPeBootImageBuildResult(
            BootWimPath: outputBootWimPath,
            SizeBytes: sizeBytes,
            InstalledComponents: installedComponents,
            InstalledLanguagePackages: installedLanguagePackages,
            UsedTemplateCache: usedTemplateCache,
            Compacted: compacted,
            CleanedOrphanMounts: cleanedOrphans,
            Warnings: warnings));
    }

    private async Task<OperationResult<VerifiedAria2Files>> ResolveAndVerifyAria2Async(CancellationToken cancellationToken)
    {
        var resolved = await _toolLocator.ResolveAsync(Aria2ToolName, cancellationToken).ConfigureAwait(false);
        if (!resolved.IsSuccess || resolved.Value is null)
        {
            return Fail<VerifiedAria2Files>(
                resolved.ErrorCode == OperationErrorCode.None ? OperationErrorCode.ProviderUnavailable : resolved.ErrorCode,
                resolved.Message ?? "aria2c não encontrado ou não verificado em Tools/.");
        }

        var location = resolved.Value;
        if (!string.Equals(location.Sha256, _expectedAria2Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return Fail<VerifiedAria2Files>(
                OperationErrorCode.HashMismatch,
                $"O SHA-256 reportado para aria2 ('{location.Sha256}') não corresponde ao pin oficial ('{_expectedAria2Sha256}').");
        }

        if (!_fileSystem.FileExists(location.ExecutablePath))
        {
            return Fail<VerifiedAria2Files>(
                OperationErrorCode.ProviderUnavailable,
                $"Executável do aria2 ausente em '{location.ExecutablePath}'.");
        }

        var actualHash = await _fileSystem.ComputeSha256HexAsync(location.ExecutablePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, _expectedAria2Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return Fail<VerifiedAria2Files>(
                OperationErrorCode.HashMismatch,
                $"O SHA-256 do binário aria2c em '{location.ExecutablePath}' ('{actualHash}') não corresponde ao pin oficial ('{_expectedAria2Sha256}').");
        }

        var exeDir = Path.GetDirectoryName(location.ExecutablePath) ?? string.Empty;
        var toolDir = string.Equals(Path.GetFileName(exeDir), "win-x64", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(exeDir) ?? exeDir
            : exeDir;

        var toolJsonPath = Path.Combine(toolDir, "tool.json");
        if (!_fileSystem.FileExists(toolJsonPath))
        {
            return Fail<VerifiedAria2Files>(
                OperationErrorCode.ProviderUnavailable,
                $"Manifesto 'tool.json' do aria2 não encontrado em '{toolJsonPath}'.");
        }

        var licenseCandidate = Path.Combine(toolDir, "LICENSE.txt");
        var licensePath = _fileSystem.FileExists(licenseCandidate) ? licenseCandidate : null;

        return OperationResults.Ok(new VerifiedAria2Files(location.ExecutablePath, toolJsonPath, licensePath));
    }

    private async Task<OperationResult> ApplyLocaleAndTimeZoneAsync(
        string dism,
        string mountDir,
        WinPeLocaleConfig locale,
        bool ptBrInstalled)
    {
        var canUseAllIntl = locale.Language.Equals("en-US", StringComparison.OrdinalIgnoreCase)
            || (ptBrInstalled && locale.Language.Equals("pt-BR", StringComparison.OrdinalIgnoreCase));

        if (canUseAllIntl)
        {
            var allIntl = await RunDismAsync(
                dism,
                ["/English", $"/Image:{mountDir}", $"/Set-AllIntl:{locale.Language}"])
                .ConfigureAwait(false);
            if (!allIntl.IsSuccess)
                return allIntl;
        }
        else
        {
            var sysLocale = await RunDismAsync(
                dism,
                ["/English", $"/Image:{mountDir}", $"/Set-SysLocale:{locale.Language}"])
                .ConfigureAwait(false);
            if (!sysLocale.IsSuccess)
                return sysLocale;

            var userLocale = await RunDismAsync(
                dism,
                ["/English", $"/Image:{mountDir}", $"/Set-UserLocale:{locale.Language}"])
                .ConfigureAwait(false);
            if (!userLocale.IsSuccess)
                return userLocale;
        }

        var inputLocale = await RunDismAsync(
            dism,
            ["/English", $"/Image:{mountDir}", $"/Set-InputLocale:{locale.Keyboard}"])
            .ConfigureAwait(false);
        if (!inputLocale.IsSuccess)
            return inputLocale;

        return await RunDismAsync(
            dism,
            ["/English", $"/Image:{mountDir}", $"/Set-TimeZone:{locale.TimeZone}"])
            .ConfigureAwait(false);
    }

    private async Task CopyAgentToolsAndStartNetAsync(
        string mountDir,
        string peAgentExecutablePath,
        VerifiedAria2Files aria2,
        WinPeAutonomousConfig config,
        IReadOnlyList<WinPeOptionalComponent> orderedOcs,
        CancellationToken cancellationToken)
    {
        var winProvisionDir = Path.Combine(mountDir, "WinProvision");
        _fileSystem.CreateDirectory(winProvisionDir);

        await _fileSystem.CopyFileAsync(
            peAgentExecutablePath,
            Path.Combine(winProvisionDir, "winpe-agent.exe"),
            overwrite: true,
            cancellationToken).ConfigureAwait(false);

        // Interface gráfica: só entra se publicada ao lado do agente; sem ela o WinPE usa o modo texto.
        var agentDir = Path.GetDirectoryName(peAgentExecutablePath)!;
        if (_fileSystem.FileExists(Path.Combine(agentDir, "winpe-ui.exe")))
        {
            foreach (var name in new[] { "winpe-ui.exe", "av_libglesv2.dll", "libHarfBuzzSharp.dll", "libSkiaSharp.dll" })
            {
                await _fileSystem.CopyFileAsync(
                    Path.Combine(agentDir, name),
                    Path.Combine(winProvisionDir, name),
                    overwrite: true,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var aria2TargetDir = Path.Combine(winProvisionDir, "Tools", Aria2ToolName);
        var aria2BinDir = Path.Combine(aria2TargetDir, "win-x64");
        _fileSystem.CreateDirectory(aria2BinDir);

        await _fileSystem.CopyFileAsync(
            aria2.ExecutablePath,
            Path.Combine(aria2BinDir, "aria2c.exe"),
            overwrite: true,
            cancellationToken).ConfigureAwait(false);

        await _fileSystem.CopyFileAsync(
            aria2.ToolJsonPath,
            Path.Combine(aria2TargetDir, "tool.json"),
            overwrite: true,
            cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(aria2.LicensePath))
        {
            await _fileSystem.CopyFileAsync(
                aria2.LicensePath,
                Path.Combine(aria2TargetDir, "LICENSE.txt"),
                overwrite: true,
                cancellationToken).ConfigureAwait(false);
        }

        var hasPowerShell = orderedOcs.Any(c =>
            c.Id.Equals(WinPeOptionalComponentIds.PowerShell, StringComparison.OrdinalIgnoreCase));
        var startNetContent = BuildStartNetContent(
            config.Behavior.OpenShellOnFatalError,
            hasPowerShell,
            config.Behavior.PostInstallAction == WinPePostInstallAction.StayInWinPe);
        var startNetPath = Path.Combine(mountDir, "Windows", "System32", "startnet.cmd");
        await _fileSystem.WriteAllBytesAsync(startNetPath, Encoding.ASCII.GetBytes(startNetContent), cancellationToken)
            .ConfigureAwait(false);
    }

    // Quando o startnet.cmd termina, o WinPE reinicia. Só pode terminar se o agente teve sucesso e não pediu para ficar.
    internal static string BuildStartNetContent(WinPeFatalErrorShell fatalErrorShell, bool hasPowerShell, bool stayInWinPe = false)
    {
        var sb = new StringBuilder();
        sb.Append("@echo off\r\n");
        sb.Append("wpeinit\r\n");
        // Interface gráfica quando presente. O agente de texto só assume se ela falhar antes de começar.
        sb.Append("if not exist X:\\WinProvision\\winpe-ui.exe goto agent\r\n");
        sb.Append("X:\\WinProvision\\winpe-ui.exe\r\n");
        sb.Append("if \"%errorlevel%\"==\"0\" goto ok\r\n");
        sb.Append("if exist X:\\winprovision-ui.started goto failed\r\n");
        sb.Append(":agent\r\n");
        sb.Append("X:\\WinProvision\\winpe-agent.exe\r\n");
        // Comparação textual: "if errorlevel 1" não pega códigos negativos (queda do processo).
        sb.Append("if \"%errorlevel%\"==\"0\" goto ok\r\n");
        sb.Append(":failed\r\n");
        sb.Append("echo [WinProvision] a instalacao terminou com erro %errorlevel%.\r\n");
        switch (fatalErrorShell)
        {
            case WinPeFatalErrorShell.PowerShell when hasPowerShell:
                sb.Append("powershell.exe -NoLogo -NoProfile\r\n");
                sb.Append("if not \"%errorlevel%\"==\"0\" cmd.exe\r\n");
                break;
            case WinPeFatalErrorShell.PowerShell:
            case WinPeFatalErrorShell.Cmd:
                sb.Append("cmd.exe\r\n");
                break;
            default:
                sb.Append("echo Pressione uma tecla para reiniciar.\r\n");
                sb.Append("pause >nul\r\n");
                break;
        }

        sb.Append("goto :eof\r\n");
        sb.Append(":ok\r\n");
        if (stayInWinPe)
            sb.Append("cmd.exe\r\n");

        return sb.ToString();
    }

    private async Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsCoreAsync(
        string dism,
        string ownedWorkDirectory)
    {
        var infoRun = await _runner.RunAsync(
            new ProcessRunOptions(dism, ["/English", "/Get-MountedImageInfo"], Timeout: DismTimeout, CloseStandardInput: true),
            CancellationToken.None).ConfigureAwait(false);

        if (infoRun.TimedOut)
            return Fail<IReadOnlyList<string>>(OperationErrorCode.Timeout, "DISM /Get-MountedImageInfo excedeu o tempo limite.");

        if (infoRun.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(infoRun.StandardError) ? infoRun.StandardOutput : infoRun.StandardError;
            return Fail<IReadOnlyList<string>>(
                OperationErrorCode.ProcessNonZeroExit,
                $"DISM /Get-MountedImageInfo falhou: {detail.Trim()}",
                infoRun.ExitCode);
        }

        var mountedDirs = ParseMountedDirectories(infoRun.StandardOutput);
        var cleaned = new List<string>();
        foreach (var mountDir in mountedDirs)
        {
            if (!IsPathInside(mountDir, ownedWorkDirectory))
                continue;

            var discard = await RunDismAsync(dism, ["/English", "/Unmount-Image", $"/MountDir:{mountDir}", "/Discard"])
                .ConfigureAwait(false);
            if (!discard.IsSuccess)
            {
                // Montagens órfãs (ex.: após reinício do host) podem ficar inacessíveis até serem remontadas.
                var remount = await RunDismAsync(dism, ["/English", "/Remount-Image", $"/MountDir:{mountDir}"])
                    .ConfigureAwait(false);
                if (!remount.IsSuccess)
                {
                    return Fail<IReadOnlyList<string>>(
                        discard.ErrorCode,
                        $"Não foi possível limpar a montagem órfã '{mountDir}': {discard.Message} (remontagem também falhou: {remount.Message})",
                        discard.NativeExitCode);
                }

                discard = await RunDismAsync(dism, ["/English", "/Unmount-Image", $"/MountDir:{mountDir}", "/Discard"])
                    .ConfigureAwait(false);
                if (!discard.IsSuccess)
                {
                    return Fail<IReadOnlyList<string>>(
                        discard.ErrorCode,
                        $"Não foi possível limpar a montagem órfã '{mountDir}': {discard.Message}",
                        discard.NativeExitCode);
                }
            }

            cleaned.Add(mountDir);
        }

        return OperationResults.Ok<IReadOnlyList<string>>(cleaned);
    }

    internal static IReadOnlyList<string> ParseMountedDirectories(string dismOutput)
    {
        if (string.IsNullOrWhiteSpace(dismOutput))
            return [];

        var results = new List<string>();
        var lines = dismOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("Mount Dir", StringComparison.OrdinalIgnoreCase))
                continue;

            var colonIndex = line.IndexOf(':');
            if (colonIndex < 0 || colonIndex + 1 >= line.Length)
                continue;

            var value = line[(colonIndex + 1)..].Trim();
            if (Path.IsPathFullyQualified(value))
                results.Add(NormalizeDirectoryPath(value));
        }

        return results;
    }

    internal static string ComputeTemplateCacheKey(
        string adkVersion,
        IReadOnlyList<WinPeOptionalComponent> orderedOcs,
        bool installPortugueseLangPack,
        WinPeLocaleConfig locale,
        int scratchSpaceMb,
        string baseWinPeWimSha256)
    {
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $"v2|{adkVersion}|wim={baseWinPeWimSha256.ToLowerInvariant()}|{string.Join(',', orderedOcs.Select(o => o.Id))}|ptbr={installPortugueseLangPack}|lang={locale.Language}|kb={locale.Keyboard}|tz={locale.TimeZone}|scratch={scratchSpaceMb}");
        var hash = SHA256.HashData(Utf8NoBom.GetBytes(payload));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    /// <summary>Tira da saída do DISM os drivers instalados com sucesso e o caminho da pasta temporária.</summary>
    private static string SummarizeDriverFailure(string message, string driverDir)
    {
        var lines = message
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.Contains("successfully", StringComparison.OrdinalIgnoreCase));
        return string.Join(' ', lines)
            .Replace(driverDir + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<OperationResult> RunDismAsync(string dismPath, IReadOnlyList<string> arguments)
    {
        var run = await _runner.RunAsync(
            new ProcessRunOptions(dismPath, arguments, Timeout: DismTimeout, CloseStandardInput: true),
            CancellationToken.None).ConfigureAwait(false);

        if (run.TimedOut)
            return OperationResult.Fail(OperationErrorCode.Timeout, "dism.exe excedeu o tempo limite.");

        if (run.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
            return OperationResult.Fail(
                OperationErrorCode.ProcessNonZeroExit,
                $"dism.exe falhou (código {run.ExitCode}): {detail.Trim()}",
                run.ExitCode);
        }

        return OperationResult.Ok();
    }

    private OperationResult<T>? EnsureElevated<T>()
    {
        if (_executionEnvironment.GetCurrent().Privilege != PrivilegeLevel.StandardUser)
            return null;

        return new OperationResult<T>(
            OperationStatus.RequiresElevation,
            default,
            OperationErrorCode.ElevationRequired,
            "A construção do boot.wim exige privilégios de administrador (DISM). Execute o aplicativo como administrador e tente novamente.");
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            _fileSystem.DeleteFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover '{path}': {ex.Message}");
        }
    }

    private static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsDriveRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return false;

        return string.Equals(
            Path.TrimEndingDirectorySeparator(fullPath),
            Path.TrimEndingDirectorySeparator(root),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathInside(string candidatePath, string parentDirectory)
    {
        var fullCandidate = NormalizeDirectoryPath(candidatePath);
        var fullParent = NormalizeDirectoryPath(parentDirectory);
        var parentWithSep = fullParent + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static OperationResult<T> Fail<T>(OperationErrorCode code, string message, int? exitCode = null) =>
        OperationResults.Fail<T>(code, message, exitCode);

    private sealed record VerifiedAria2Files(string ExecutablePath, string ToolJsonPath, string? LicensePath);
}
