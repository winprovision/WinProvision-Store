using System.Runtime.ExceptionServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Diagnostics;
using WinProvision.Core.Elevation;
using WinProvision.Extensions.WinPe.Agent;

namespace WinProvision.Extensions.WinPe.Build;

/// <summary>
/// Motor de geração da mídia WinPE autônoma: valida ambiente ADK, configuração, entradas e destino
/// (inclusive o pendrive USB escolhido) antes de iniciar etapas demoradas, trabalha integralmente em
/// uma pasta protegida (ACL restrita a Administrators/SYSTEM sob <c>%ProgramData%\WinProvision-WinPeWork</c>),
/// constrói o <c>boot.wim</c>, prepara o staging protegido e copia/gera ISO, pendrive ou pasta final
/// com progresso geral único (0% a 100%).
/// </summary>
public sealed class WinPeAutonomousMediaGenerator : IWinPeAutonomousMediaGenerator
{
    private const long Fat32LimitBytes = 4L * 1024 * 1024 * 1024;
    private const long EstimatedWinPeOverheadBytes = 1024L * 1024 * 1024;

    private readonly IWinPeEnvironmentDetector _environmentDetector;
    private readonly IWinPeBootImageBuilder _bootImageBuilder;
    private readonly IWinPeAutonomousMediaStager _mediaStager;
    private readonly IWinPeAutonomousIsoBuilder _isoBuilder;
    private readonly IWinPeUsbMediaCreator _usbMediaCreator;
    private readonly IExecutionEnvironment _executionEnvironment;
    private readonly IWinPeProtectedWorkRoot _protectedWorkRoot;
    private readonly IWinPeBuildFileSystem _fileSystem;
    private readonly Func<string?> _peAgentExecutableResolver;
    private readonly WindowsImageCacheService? _imageCacheService;
    private readonly Func<string, (long FreeBytes, string? DriveFormat)?> _volumeProbe;

    public WinPeAutonomousMediaGenerator(
        IWinPeEnvironmentDetector environmentDetector,
        IWinPeBootImageBuilder bootImageBuilder,
        IWinPeAutonomousMediaStager mediaStager,
        IWinPeAutonomousIsoBuilder isoBuilder,
        IWinPeUsbMediaCreator usbMediaCreator,
        IExecutionEnvironment executionEnvironment,
        Func<string?> peAgentExecutableResolver,
        IWinPeBuildFileSystem? fileSystem = null,
        IWinPeProtectedWorkRoot? protectedWorkRoot = null,
        WindowsImageCacheService? imageCacheService = null,
        Func<string, (long FreeBytes, string? DriveFormat)?>? volumeProbe = null)
    {
        _environmentDetector = environmentDetector ?? throw new ArgumentNullException(nameof(environmentDetector));
        _bootImageBuilder = bootImageBuilder ?? throw new ArgumentNullException(nameof(bootImageBuilder));
        _mediaStager = mediaStager ?? throw new ArgumentNullException(nameof(mediaStager));
        _isoBuilder = isoBuilder ?? throw new ArgumentNullException(nameof(isoBuilder));
        _usbMediaCreator = usbMediaCreator ?? throw new ArgumentNullException(nameof(usbMediaCreator));
        _executionEnvironment = executionEnvironment ?? throw new ArgumentNullException(nameof(executionEnvironment));
        _peAgentExecutableResolver = peAgentExecutableResolver ?? throw new ArgumentNullException(nameof(peAgentExecutableResolver));
        _fileSystem = fileSystem ?? RealWinPeBuildFileSystem.Instance;
        _protectedWorkRoot = protectedWorkRoot ?? new WindowsWinPeProtectedWorkRoot(fileSystem: _fileSystem);
        _imageCacheService = imageCacheService;
        _volumeProbe = volumeProbe ?? ProbeVolumeDefault;
    }

    public async Task<OperationResult<WinPeAutonomousMediaGenerationResult>> GenerateAsync(
        WinPeAutonomousMediaGenerationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 1. Exige processo já elevado antes de qualquer ação.
        if (_executionEnvironment.GetCurrent().Privilege == PrivilegeLevel.StandardUser)
        {
            return new OperationResult<WinPeAutonomousMediaGenerationResult>(
                OperationStatus.RequiresElevation,
                default,
                OperationErrorCode.ElevationRequired,
                "A geração da mídia WinPE exige privilégios de administrador.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OperationProgress("winpe.validate", 1, "Validando configuração, ambiente ADK e destino..."));

        // 2. Validar configuração declarativa.
        if (request.Config is null)
            return Fail(OperationErrorCode.InvalidArgument, "A configuração WinPE é obrigatória.");

        var configValidation = WinPeConfigValidator.Validate(request.Config);
        if (!configValidation.IsValid)
        {
            var summary = string.Join("; ", configValidation.Errors.Select(e => $"[{e.Code}] {e.Message}"));
            return Fail(OperationErrorCode.InvalidArgument, $"Configuração WinPE inválida: {summary}");
        }

        // 3. Validar alvo de saída escolhido pelo usuário (ISO, USB ou Pasta).
        var target = request.Config.WinPe.OutputTarget;
        var protectedRoot = NormalizeDirectoryPath(_protectedWorkRoot.WorkRootDirectory);
        string? normalizedIsoPath = null;
        string? normalizedFolderOutput = null;

        switch (target)
        {
            case WinPeOutputTarget.Iso:
                if (request.Iso is null)
                    return Fail(OperationErrorCode.InvalidArgument, "Os parâmetros do destino ISO são obrigatórios.");
                if (string.IsNullOrWhiteSpace(request.Iso.OutputIsoPath)
                    || !Path.IsPathFullyQualified(request.Iso.OutputIsoPath)
                    || !request.Iso.OutputIsoPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto terminado em '.iso' para a imagem ISO.");
                }

                normalizedIsoPath = Path.GetFullPath(request.Iso.OutputIsoPath);
                if (IsPathInsideOrEqual(normalizedIsoPath, protectedRoot))
                    return Fail(OperationErrorCode.InvalidArgument, "O arquivo ISO de saída deve ficar fora da pasta interna protegida WinPeWork.");
                if (_fileSystem.FileExists(normalizedIsoPath) || _fileSystem.DirectoryExists(normalizedIsoPath))
                    return Fail(OperationErrorCode.InvalidArgument, $"O destino '{normalizedIsoPath}' já existe.");
                break;

            case WinPeOutputTarget.UsbDualPartition:
                if (request.Usb is null)
                    return Fail(OperationErrorCode.InvalidArgument, "Os parâmetros do destino USB são obrigatórios.");
                if (!request.Usb.ConfirmErase)
                    return Fail(OperationErrorCode.InvalidArgument, "Confirmação explícita obrigatória (ConfirmErase = true) antes de apagar o disco USB.");
                if (request.Usb.DiskNumber < 0)
                    return Fail(OperationErrorCode.InvalidArgument, "Número de disco USB inválido.");
                if (request.Usb.ExpectedSizeBytes <= 0)
                    return Fail(OperationErrorCode.InvalidArgument, "Tamanho esperado do disco USB inválido.");
                break;

            case WinPeOutputTarget.Folder:
                if (request.Folder is null || string.IsNullOrWhiteSpace(request.Folder.OutputDirectory) || !Path.IsPathFullyQualified(request.Folder.OutputDirectory))
                    return Fail(OperationErrorCode.InvalidArgument, "Informe um caminho absoluto para a pasta de destino.");

                normalizedFolderOutput = NormalizeDirectoryPath(request.Folder.OutputDirectory);
                if (IsDriveRoot(normalizedFolderOutput))
                    return Fail(OperationErrorCode.InvalidArgument, $"A pasta de destino não pode ser a raiz de uma unidade ('{normalizedFolderOutput}').");
                if (IsPathInsideOrEqual(normalizedFolderOutput, protectedRoot) || IsPathInsideOrEqual(protectedRoot, normalizedFolderOutput))
                    return Fail(OperationErrorCode.InvalidArgument, "A pasta de destino não pode coincidir nem sobrepor a pasta interna protegida WinPeWork.");
                if (_fileSystem.IsReparsePoint(normalizedFolderOutput))
                    return Fail(OperationErrorCode.InvalidArgument, $"A pasta de destino '{normalizedFolderOutput}' é uma junção ou link simbólico (reparse point) e foi recusada por segurança.");
                if (_fileSystem.FileExists(normalizedFolderOutput))
                    return Fail(OperationErrorCode.InvalidArgument, $"O destino '{normalizedFolderOutput}' já existe como arquivo.");
                if (_fileSystem.DirectoryExists(normalizedFolderOutput)
                    && !_fileSystem.IsDirectoryEmpty(normalizedFolderOutput)
                    && !_fileSystem.FileExists(Path.Combine(normalizedFolderOutput, WinPeAutonomousMediaStager.MediaMarkerFileName)))
                {
                    return Fail(
                        OperationErrorCode.InvalidArgument,
                        $"A pasta de destino '{normalizedFolderOutput}' não está vazia e não possui o marcador do WinProvision.");
                }
                break;

            default:
                return Fail(OperationErrorCode.InvalidArgument, $"Destino de saída não suportado: '{target}'.");
        }

        // 4. Validar winpe-agent.exe ao lado do app.
        var peAgentPath = _peAgentExecutableResolver();
        if (string.IsNullOrWhiteSpace(peAgentPath)
            || !Path.IsPathFullyQualified(peAgentPath)
            || !_fileSystem.FileExists(peAgentPath))
        {
            return Fail(
                OperationErrorCode.PackageNotFound,
                $"Executável winpe-agent.exe não encontrado em '{peAgentPath}'.");
        }

        // 5. Validar caminhos opcionais de entrada antes de qualquer passo demorado.
        var inputValidation = await ValidateOptionalInputsAsync(request, cancellationToken).ConfigureAwait(false);
        if (!inputValidation.IsSuccess)
            return Fail(inputValidation.ErrorCode, inputValidation.Message!);

        // 6. Detectar e validar ambiente Windows ADK / WinPE.
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OperationProgress("winpe.validate", 2, "Detectando Windows ADK e complemento WinPE..."));

        var env = await _environmentDetector.DetectAsync(cancellationToken).ConfigureAwait(false);
        var envValidation = ValidateAdkEnvironment(env, target, request.Iso?.BootWithoutPrompt == true);
        if (!envValidation.IsSuccess)
            return Fail(envValidation.ErrorCode, envValidation.Message!);

        // 7. Preparar raiz protegida (%ProgramData%\WinProvision-WinPeWork) e subpasta isolada (GUID) com ACL restrita.
        cancellationToken.ThrowIfCancellationRequested();
        var exclusive = _protectedWorkRoot.AcquireExclusiveUse();
        if (!exclusive.IsSuccess || exclusive.Value is null)
            return PropagateFailure(exclusive, "Não foi possível reservar a pasta de trabalho protegida.");

        // Mantida até o fim: a limpeza de sobras desmontaria e apagaria a pasta de outra geração em andamento.
        using var exclusiveUse = exclusive.Value;
        var sessionResult = _protectedWorkRoot.PrepareRunSession();
        if (!sessionResult.IsSuccess || sessionResult.Value is null)
            return PropagateFailure(sessionResult, "Não foi possível preparar a pasta de trabalho protegida.");

        var session = sessionResult.Value;
        var warnings = new List<string>(configValidation.Warnings.Select(w => $"[{w.Code}] {w.Message}"));
        var bootBuildStarted = false;

        OperationResult<WinPeAutonomousMediaGenerationResult> outcome;
        Exception? unhandled = null;

        try
        {
            // 8. Limpar sobras de execuções anteriores sob WinPeWork (inclusive montagens órfãs do DISM).
            await CleanupPreviousRunsAsync(env, session.RunDirectory, warnings, cancellationToken).ConfigureAwait(false);

            // 9. Pré-validar o pendrive USB escolhido ANTES de construir o boot.wim.
            if (target == WinPeOutputTarget.UsbDualPartition)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.validate", 4, "Validando elegibilidade e identidade do pendrive USB..."));

                var usbPrecheck = await PreValidateUsbTargetAsync(request.Usb!, session.StagingDirectory, cancellationToken).ConfigureAwait(false);
                if (!usbPrecheck.IsSuccess)
                {
                    outcome = Fail(usbPrecheck.ErrorCode, usbPrecheck.Message!);
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }
            }

            // 9b. Imagem oficial incluída na mídia: baixar se ainda não veio pronta da GUI, e checar espaço/FAT32 antes do boot.wim.
            var effectiveLocalImagePath = request.LocalImageSourcePath;
            var effectiveOfficialHash = request.OfficialImageExpectedHash;
            long imageSizeBytes = !string.IsNullOrWhiteSpace(effectiveLocalImagePath) && _fileSystem.FileExists(effectiveLocalImagePath)
                ? _fileSystem.GetFileLength(effectiveLocalImagePath)
                : 0;

            if (request.Config.Image.Source == WinPeImageSource.IncludeOfficialEsd && string.IsNullOrWhiteSpace(effectiveLocalImagePath))
            {
                if (_imageCacheService is null)
                {
                    outcome = Fail(OperationErrorCode.InvalidArgument, "O serviço de download da imagem oficial não está configurado neste processo.");
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }

                var resolved = await _imageCacheService.ResolveImageAsync(request.Config.Image.Download, cancellationToken).ConfigureAwait(false);
                if (!resolved.IsSuccess || resolved.Value is null)
                {
                    outcome = PropagateFailure(resolved, "Não foi possível localizar a imagem oficial no catálogo.");
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }

                imageSizeBytes = resolved.Value.SizeBytes;
                var earlySpaceCheck = ValidateStorageAndFileSystem(target, protectedRoot, normalizedIsoPath, normalizedFolderOutput, request.Usb, imageSizeBytes);
                if (!earlySpaceCheck.IsSuccess)
                {
                    outcome = Fail(earlySpaceCheck.ErrorCode, earlySpaceCheck.Message!);
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }

                var cacheDir = !string.IsNullOrWhiteSpace(request.ImageCacheDirectory)
                    ? request.ImageCacheDirectory
                    : Path.Combine(session.RunDirectory, "official-image");
                var dlResult = await _imageCacheService.EnsureDownloadedAsync(
                    request.Config.Image.Download,
                    cacheDir,
                    ScaleProgress(progress, "esd.download", 5, 25),
                    cancellationToken).ConfigureAwait(false);
                if (!dlResult.IsSuccess)
                {
                    outcome = PropagateFailure(dlResult, "Falha ao baixar a imagem oficial do Windows.");
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }

                effectiveLocalImagePath = dlResult.Value.FilePath;
                effectiveOfficialHash = dlResult.Value.Image.Hash;
                imageSizeBytes = dlResult.Value.Image.SizeBytes;
            }
            else if (imageSizeBytes > 0)
            {
                var spaceCheck = ValidateStorageAndFileSystem(target, protectedRoot, normalizedIsoPath, normalizedFolderOutput, request.Usb, imageSizeBytes);
                if (!spaceCheck.IsSuccess)
                {
                    outcome = Fail(spaceCheck.ErrorCode, spaceCheck.Message!);
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }
            }

            progress?.Report(new OperationProgress("winpe.validate", 5, "Pré-validação concluída. Iniciando construção do boot.wim..."));

            // 10. Se houver drivers para injetar no boot.wim, copia-os para pasta protegida pulando reparse points.
            IReadOnlyList<string>? protectedDriverDirs = null;
            if (request.Config.WinPe.InjectDriversIntoBootWim && !string.IsNullOrWhiteSpace(request.DriversSourceDirectory))
            {
                var safeDriversDir = Path.Combine(session.RunDirectory, "drivers-safe");
                var copiedAny = await CopyDirectorySkippingReparsePointsAsync(
                    request.DriversSourceDirectory,
                    safeDriversDir,
                    warnings,
                    cancellationToken).ConfigureAwait(false);
                if (copiedAny)
                    protectedDriverDirs = [safeDriversDir];
            }

            // 11. Construir boot.wim na pasta protegida (5% -> 55%).
            cancellationToken.ThrowIfCancellationRequested();
            var bootWimPath = Path.Combine(session.BootWorkDirectory, "boot.wim");
            bootBuildStarted = true;
            var bootResult = await _bootImageBuilder.BuildAsync(
                new WinPeBootImageBuildRequest(
                    Environment: env,
                    Config: request.Config,
                    WorkDirectory: session.BootWorkDirectory,
                    PeAgentExecutablePath: peAgentPath,
                    OutputBootWimPath: bootWimPath,
                    DriverDirectories: protectedDriverDirs,
                    TemplateCacheDirectory: session.TemplateCacheDirectory),
                ScaleProgress(progress, "winpe.boot", 5, 55),
                cancellationToken).ConfigureAwait(false);

            if (!bootResult.IsSuccess || bootResult.Value is null)
            {
                outcome = PropagateFailure(bootResult, "Falha ao construir boot.wim.");
                return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
            }

            warnings.AddRange(bootResult.Value.Warnings);

            // 12. Preparar staging da mídia sempre na pasta protegida (55% -> 80%).
            cancellationToken.ThrowIfCancellationRequested();
            var stageResult = await _mediaStager.StageAsync(
                new WinPeAutonomousMediaStageRequest(
                    Environment: env,
                    Config: request.Config,
                    BootWimPath: bootResult.Value.BootWimPath,
                    OutputDirectory: session.StagingDirectory,
                    AnswerFileSourcePath: request.AnswerFileSourcePath,
                    OemSourceDirectory: request.OemSourceDirectory,
                    DriversSourceDirectory: request.DriversSourceDirectory,
                    PackagesSourceDirectory: request.PackagesSourceDirectory,
                    BootstrapSourceDirectory: request.BootstrapSourceDirectory,
                    LocalImageSourcePath: effectiveLocalImagePath,
                    WindowsReleasesCatalogJson: request.WindowsReleasesCatalogJson,
                    OfficialImageExpectedHash: effectiveOfficialHash),
                ScaleProgress(progress, "winpe.stage", 55, 80),
                cancellationToken).ConfigureAwait(false);

            if (!stageResult.IsSuccess || stageResult.Value is null)
            {
                outcome = PropagateFailure(stageResult, "Falha ao preparar a estrutura da mídia WinPE.");
                return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
            }

            warnings.AddRange(stageResult.Value.Warnings);

            // 13. Gerar saída final (80% -> 100%).
            var finalResult = new WinPeAutonomousMediaGenerationResult
            {
                Target = target,
                StagingDirectory = stageResult.Value.OutputDirectory,
                BootWimPath = stageResult.Value.BootWimPath,
                ConfigPath = stageResult.Value.ConfigPath,
                ManifestPath = stageResult.Value.ManifestPath,
                AnswerFilePath = stageResult.Value.AnswerFilePath,
                Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
            };

            if (target == WinPeOutputTarget.Folder)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress("winpe.folder", 85, "Copiando mídia pronta para a pasta de destino..."));

                var copyResult = await CopyProtectedStagingToUserFolderAsync(
                    stageResult.Value.OutputDirectory,
                    normalizedFolderOutput!,
                    cancellationToken).ConfigureAwait(false);
                if (!copyResult.IsSuccess)
                {
                    outcome = Fail(copyResult.ErrorCode, copyResult.Message!);
                    return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
                }

                finalResult.OutputFolderPath = normalizedFolderOutput;
                finalResult.StagingDirectory = normalizedFolderOutput!;
                finalResult.BootWimPath = Path.Combine(normalizedFolderOutput!, "sources", "boot.wim");
                finalResult.ConfigPath = Path.Combine(normalizedFolderOutput!, ProvisioningMediaLayout.WinPeConfigRelativePath);
                finalResult.ManifestPath = Path.Combine(normalizedFolderOutput!, ProvisioningMediaLayout.WinPeManifestRelativePath);
                finalResult.AnswerFilePath = stageResult.Value.AnswerFilePath is null
                    ? null
                    : Path.Combine(normalizedFolderOutput!, Path.GetRelativePath(stageResult.Value.OutputDirectory, stageResult.Value.AnswerFilePath));

                progress?.Report(new OperationProgress("winpe.done", 100, "Pasta da mídia WinPE gerada com sucesso."));
                outcome = OperationResults.Ok(finalResult, "Pasta da mídia WinPE gerada com sucesso.");
            }
            else if (target == WinPeOutputTarget.Iso)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isoResult = await _isoBuilder.BuildAsync(
                    new WinPeAutonomousIsoBuildRequest(
                        Environment: env,
                        MediaDirectory: stageResult.Value.OutputDirectory,
                        OutputIsoPath: normalizedIsoPath!,
                        BootWithoutPrompt: request.Iso!.BootWithoutPrompt),
                    ScaleProgress(progress, "winpe.iso", 80, 100),
                    cancellationToken).ConfigureAwait(false);

                if (!isoResult.IsSuccess || isoResult.Value is null)
                {
                    outcome = PropagateFailure(isoResult, "Falha ao gerar a imagem ISO.");
                }
                else
                {
                    finalResult.OutputIsoPath = isoResult.Value.OutputIsoPath;
                    finalResult.OutputIsoSizeBytes = isoResult.Value.SizeBytes;
                    progress?.Report(new OperationProgress("winpe.done", 100, "Imagem ISO WinPE gerada com sucesso."));
                    outcome = OperationResults.Ok(finalResult, "Imagem ISO WinPE gerada com sucesso.");
                }
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                var usbResult = await _usbMediaCreator.CreateAsync(
                    new WinPeUsbMediaCreationRequest(
                        MediaDirectory: stageResult.Value.OutputDirectory,
                        DiskNumber: request.Usb!.DiskNumber,
                        ExpectedModel: request.Usb.ExpectedModel,
                        ExpectedSerial: request.Usb.ExpectedSerial,
                        ExpectedSizeBytes: request.Usb.ExpectedSizeBytes,
                        ConfirmErase: request.Usb.ConfirmErase,
                        AllowLargeDisk: request.Usb.AllowLargeDisk),
                    ScaleProgress(progress, "winpe.usb", 80, 100),
                    cancellationToken).ConfigureAwait(false);

                if (!usbResult.IsSuccess || usbResult.Value is null)
                {
                    outcome = PropagateFailure(usbResult, "Falha ao gravar o pendrive USB.");
                }
                else
                {
                    warnings.AddRange(usbResult.Value.Warnings);
                    finalResult.Warnings = warnings.Distinct(StringComparer.Ordinal).ToList();
                    finalResult.UsbDiskNumber = usbResult.Value.DiskNumber;
                    finalResult.UsbFat32VolumeRoot = usbResult.Value.Fat32VolumeRoot;
                    finalResult.UsbNtfsVolumeRoot = usbResult.Value.NtfsVolumeRoot;
                    finalResult.UsbBootFilesCopied = usbResult.Value.BootFilesCopied;
                    finalResult.UsbDataFilesCopied = usbResult.Value.DataFilesCopied;
                    finalResult.UsbTotalBytesCopied = usbResult.Value.TotalBytesCopied;

                    progress?.Report(new OperationProgress("winpe.done", 100, "Pendrive WinPE criado e verificado com sucesso."));
                    outcome = OperationResults.Ok(finalResult, "Pendrive WinPE criado e verificado com sucesso.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = OperationResults.Cancelled<WinPeAutonomousMediaGenerationResult>("Geração da mídia WinPE cancelada.");
        }
        catch (Exception ex)
        {
            unhandled = ex;
            outcome = Fail(OperationErrorCode.Unknown, ex.Message);
        }

        return await FinalizeWithCleanupAsync(env, session, bootBuildStarted, outcome, unhandled).ConfigureAwait(false);
    }

    private async Task<OperationResult<WinPeAutonomousMediaGenerationResult>> FinalizeWithCleanupAsync(
        WinPeEnvironmentStatus env,
        WinPeProtectedWorkSession session,
        bool bootBuildStarted,
        OperationResult<WinPeAutonomousMediaGenerationResult> outcome,
        Exception? unhandled)
    {
        var cleanup = await CleanupCurrentRunAsync(env, session, bootBuildStarted).ConfigureAwait(false);
        if (!cleanup.IsSuccess)
        {
            var detail = cleanup.Message!;
            // A mídia já foi gerada: a sobra vira aviso e a próxima execução tenta limpá-la de novo.
            if (outcome.IsSuccess && outcome.Value is not null)
            {
                AppLog.Warn(detail);
                outcome.Value.Warnings = [.. outcome.Value.Warnings, detail];
                return outcome;
            }

            return new OperationResult<WinPeAutonomousMediaGenerationResult>(
                outcome.Status,
                outcome.Value,
                outcome.ErrorCode,
                $"{outcome.Message} {detail}".Trim(),
                outcome.NativeExitCode);
        }

        if (unhandled is not null)
            ExceptionDispatchInfo.Capture(unhandled).Throw();

        return outcome;
    }

    private async Task<OperationResult> CleanupCurrentRunAsync(
        WinPeEnvironmentStatus env,
        WinPeProtectedWorkSession session,
        bool bootBuildStarted)
    {
        if (bootBuildStarted
            && _fileSystem.DirectoryExists(session.BootWorkDirectory)
            && _fileSystem.FileExists(Path.Combine(session.BootWorkDirectory, WinPeBootImageBuilder.WorkMarkerFileName)))
        {
            var unmountCheck = await _bootImageBuilder.CleanupOrphanMountsAsync(
                env, session.BootWorkDirectory, CancellationToken.None).ConfigureAwait(false);
            if (!unmountCheck.IsSuccess)
            {
                return OperationResult.Fail(
                    unmountCheck.ErrorCode == OperationErrorCode.None ? OperationErrorCode.ProcessNonZeroExit : unmountCheck.ErrorCode,
                    $"A pasta temporária '{session.RunDirectory}' foi preservada porque o DISM deixou uma montagem presa: {unmountCheck.Message}",
                    unmountCheck.NativeExitCode);
            }
        }

        try
        {
            if (_fileSystem.IsReparsePoint(session.RunDirectory))
                _fileSystem.DeleteDirectory(session.RunDirectory, recursive: false);
            else if (_fileSystem.DirectoryExists(session.RunDirectory))
                _fileSystem.DeleteDirectory(session.RunDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Não foi possível remover a pasta temporária '{session.RunDirectory}': {ex.Message}");
        }

        return OperationResult.Ok();
    }

    private async Task CleanupPreviousRunsAsync(
        WinPeEnvironmentStatus env,
        string currentRunDirectory,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        foreach (var previousRun in _protectedWorkRoot.EnumeratePreviousRunDirectories(excludeRunDirectory: currentRunDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (_fileSystem.IsReparsePoint(previousRun))
                {
                    _fileSystem.DeleteDirectory(previousRun, recursive: false);
                    continue;
                }

                var previousBootWork = Path.Combine(previousRun, "boot-work");
                if (_fileSystem.DirectoryExists(previousBootWork)
                    && !_fileSystem.IsReparsePoint(previousBootWork)
                    && _fileSystem.FileExists(Path.Combine(previousBootWork, WinPeBootImageBuilder.WorkMarkerFileName)))
                {
                    var unmount = await _bootImageBuilder.CleanupOrphanMountsAsync(
                        env, previousBootWork, cancellationToken).ConfigureAwait(false);
                    if (!unmount.IsSuccess)
                    {
                        warnings.Add($"Execução anterior preservada em '{previousRun}' porque o DISM manteve uma montagem presa: {unmount.Message}");
                        continue;
                    }
                }

                _fileSystem.DeleteDirectory(previousRun, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Não foi possível limpar sobra anterior '{previousRun}': {ex.Message}");
            }
        }
    }

    private async Task<OperationResult> CopyProtectedStagingToUserFolderAsync(
        string protectedStagingDir,
        string userDestinationDir,
        CancellationToken cancellationToken)
    {
        if (_fileSystem.IsReparsePoint(userDestinationDir))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"A pasta de destino '{userDestinationDir}' é um reparse point e foi recusada por segurança.");
        }

        if (_fileSystem.FileExists(userDestinationDir))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"O destino '{userDestinationDir}' já existe como arquivo.");
        }

        var markerPath = Path.Combine(userDestinationDir, WinPeAutonomousMediaStager.MediaMarkerFileName);
        if (_fileSystem.DirectoryExists(userDestinationDir))
        {
            if (!_fileSystem.IsDirectoryEmpty(userDestinationDir))
            {
                if (!_fileSystem.FileExists(markerPath))
                {
                    return OperationResult.Fail(
                        OperationErrorCode.InvalidArgument,
                        $"A pasta de destino '{userDestinationDir}' não está vazia e não possui o marcador do WinProvision.");
                }

                // Limpa conteúdo anterior da pasta própria sem seguir junções/symlinks.
                foreach (var file in _fileSystem.EnumerateFiles(userDestinationDir, recursive: false))
                {
                    if (string.Equals(Path.GetFileName(file), WinPeAutonomousMediaStager.MediaMarkerFileName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    _fileSystem.DeleteFile(file);
                }

                foreach (var dir in _fileSystem.EnumerateDirectories(userDestinationDir))
                {
                    var isLink = _fileSystem.IsReparsePoint(dir);
                    _fileSystem.DeleteDirectory(dir, recursive: !isLink);
                }
            }
        }
        else
        {
            _fileSystem.CreateDirectory(userDestinationDir);
        }

        // Copia todos os arquivos do staging protegido para a pasta final do usuário.
        var fullStaging = NormalizeDirectoryPath(protectedStagingDir);
        foreach (var file in _fileSystem.EnumerateFiles(fullStaging, recursive: true))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_fileSystem.IsReparsePoint(file))
                continue;

            var relative = Path.GetRelativePath(fullStaging, file);
            var targetPath = Path.Combine(userDestinationDir, relative);
            await _fileSystem.CopyFileAsync(file, targetPath, overwrite: true, cancellationToken).ConfigureAwait(false);
        }

        return OperationResult.Ok();
    }

    private async Task<bool> CopyDirectorySkippingReparsePointsAsync(
        string sourceDirectory,
        string destinationDirectory,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var fullSource = NormalizeDirectoryPath(sourceDirectory);
        if (_fileSystem.IsReparsePoint(fullSource))
        {
            warnings.Add($"Pasta de drivers ignorada por ser junção ou link simbólico: '{fullSource}'.");
            return false;
        }

        var copiedAny = false;
        var pending = new Queue<string>();
        pending.Enqueue(fullSource);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Dequeue();

            foreach (var file in _fileSystem.EnumerateFiles(current, recursive: false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_fileSystem.IsReparsePoint(file))
                {
                    warnings.Add($"Link simbólico de arquivo ignorado nos drivers: '{file}'.");
                    continue;
                }

                var relative = Path.GetRelativePath(fullSource, file);
                var target = Path.Combine(destinationDirectory, relative);
                await _fileSystem.CopyFileAsync(file, target, overwrite: true, cancellationToken).ConfigureAwait(false);
                copiedAny = true;
            }

            foreach (var subDir in _fileSystem.EnumerateDirectories(current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_fileSystem.IsReparsePoint(subDir))
                {
                    warnings.Add($"Junção ou link simbólico de diretório ignorado nos drivers: '{subDir}'.");
                    continue;
                }

                pending.Enqueue(subDir);
            }
        }

        return copiedAny;
    }

    private async Task<OperationResult> ValidateOptionalInputsAsync(
        WinPeAutonomousMediaGenerationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Config.AnswerFile.Mode != WinPeAnswerFileMode.None)
        {
            if (string.IsNullOrWhiteSpace(request.AnswerFileSourcePath)
                || !Path.IsPathFullyQualified(request.AnswerFileSourcePath)
                || !_fileSystem.FileExists(request.AnswerFileSourcePath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Arquivo de resposta não encontrado em '{request.AnswerFileSourcePath}'.");
            }

            if (_fileSystem.IsReparsePoint(request.AnswerFileSourcePath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"O arquivo de resposta '{request.AnswerFileSourcePath}' é um link simbólico (reparse point) e foi recusado por segurança.");
            }

            var length = _fileSystem.GetFileLength(request.AnswerFileSourcePath);
            if (length <= 0 || length > WinPeConfigLoader.MaxAnswerFileBytes)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    "O arquivo de resposta está vazio ou excede o limite de 5 MB.");
            }

            var answerBytes = await _fileSystem.ReadAllBytesAsync(request.AnswerFileSourcePath, cancellationToken).ConfigureAwait(false);
            var xmlValidation = ValidateAnswerXml(answerBytes, preparedByApp: !string.IsNullOrWhiteSpace(request.BootstrapSourceDirectory));
            if (!xmlValidation.IsSuccess)
                return xmlValidation;
        }

        if (request.Config.Image.Source == WinPeImageSource.LocalMedia
            && string.IsNullOrWhiteSpace(request.LocalImageSourcePath))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                "O modo de imagem local exige informar o caminho do arquivo .esd, .wim ou .swm.");
        }

        if (!string.IsNullOrWhiteSpace(request.LocalImageSourcePath))
        {
            if (!Path.IsPathFullyQualified(request.LocalImageSourcePath)
                || !_fileSystem.FileExists(request.LocalImageSourcePath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.PackageNotFound,
                    $"Imagem local não encontrada em '{request.LocalImageSourcePath}'.");
            }

            if (_fileSystem.IsReparsePoint(request.LocalImageSourcePath))
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"A imagem local '{request.LocalImageSourcePath}' é um link simbólico (reparse point) e foi recusada por segurança.");
            }

            var isIncludeOfficial = request.Config.Image.Source == WinPeImageSource.IncludeOfficialEsd;
            var extOk = isIncludeOfficial
                ? request.LocalImageSourcePath.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
                : request.LocalImageSourcePath.EndsWith(".esd", StringComparison.OrdinalIgnoreCase)
                    || request.LocalImageSourcePath.EndsWith(".wim", StringComparison.OrdinalIgnoreCase)
                    || request.LocalImageSourcePath.EndsWith(".swm", StringComparison.OrdinalIgnoreCase);
            if (!extOk)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    isIncludeOfficial
                        ? "A imagem oficial incluída na mídia deve ter extensão .esd."
                        : "A imagem local deve ter extensão .esd, .wim ou .swm.");
            }

            if (_fileSystem.GetFileLength(request.LocalImageSourcePath) <= 0)
                return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"A imagem local '{request.LocalImageSourcePath}' está vazia.");

            if (!isIncludeOfficial)
            {
                var naming = WinPeLocalImageNaming.Validate(request.Config.Image.Local, request.LocalImageSourcePath);
                if (!naming.IsSuccess)
                    return naming;
            }
        }

        if (request.Config.Oem.Enabled
            && !string.IsNullOrWhiteSpace(request.OemSourceDirectory)
            && (!Path.IsPathFullyQualified(request.OemSourceDirectory) || !_fileSystem.DirectoryExists(request.OemSourceDirectory)))
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Pasta '$OEM$' de origem não encontrada: '{request.OemSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.DriversSourceDirectory)
            && (!Path.IsPathFullyQualified(request.DriversSourceDirectory) || !_fileSystem.DirectoryExists(request.DriversSourceDirectory)))
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Pasta de drivers de origem não encontrada: '{request.DriversSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.PackagesSourceDirectory)
            && (!Path.IsPathFullyQualified(request.PackagesSourceDirectory) || !_fileSystem.DirectoryExists(request.PackagesSourceDirectory)))
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Pasta de pacotes MSU de origem não encontrada: '{request.PackagesSourceDirectory}'.");
        }

        if (!string.IsNullOrWhiteSpace(request.BootstrapSourceDirectory)
            && (!Path.IsPathFullyQualified(request.BootstrapSourceDirectory) || !_fileSystem.DirectoryExists(request.BootstrapSourceDirectory)))
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Pasta de bootstrap WinProvision de origem não encontrada: '{request.BootstrapSourceDirectory}'.");
        }

        // Antes de montar o boot.wim: a pasta App vai para o Windows novo e sem o MSI nada a aplica.
        if (!string.IsNullOrWhiteSpace(request.BootstrapSourceDirectory)
            && WinPeAppFolder.RequireInstaller(request.BootstrapSourceDirectory, _fileSystem) is { IsSuccess: false } noInstaller)
        {
            return noInstaller;
        }

        return OperationResult.Ok();
    }

    private static OperationResult ValidateAnswerXml(byte[] bytes, bool preparedByApp)
    {
        try
        {
            var xmlText = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            using var sr = new StringReader(xmlText);
            using var reader = XmlReader.Create(sr, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersFromEntities = 0,
            });
            var doc = XDocument.Load(reader);
            var hasWindowsPeCommands = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("settings", StringComparison.OrdinalIgnoreCase)
                    && string.Equals((string?)e.Attribute("pass"), "windowsPE", StringComparison.OrdinalIgnoreCase))
                .Descendants()
                .Any(e => e.Name.LocalName.Equals("RunSynchronousCommand", StringComparison.OrdinalIgnoreCase));

            if (hasWindowsPeCommands)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    "O arquivo de resposta contém RunSynchronousCommand no pass 'windowsPE', o que causaria execução dupla no WinPE autônomo.");
            }

            // Sem a pasta App o WinProvision não prepara o computador, e as contas são escolha de quem montou o arquivo.
            return preparedByApp && NonAdministratorAccount(doc) is { } account
                ? OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"A conta '{account}' do arquivo de resposta não é administradora. A primeira conta local e a do logon automático precisam ser: é nelas que o WinProvision prepara o computador.")
                : OperationResult.Ok();
        }
        catch (XmlException ex)
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Arquivo de resposta XML inválido: {ex.Message}");
        }
    }

    /// <summary>A primeira conta local ou a do logon automático, se alguma delas não for administradora.</summary>
    private static string? NonAdministratorAccount(XDocument document)
    {
        static string Child(XElement element, string name) =>
            element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        bool IsAdministrator(XElement account) => Child(account, "Group").Split(';', StringSplitOptions.TrimEntries)
            .Contains("Administrators", StringComparer.OrdinalIgnoreCase);

        var accounts = document.Descendants().Where(e => e.Name.LocalName == "LocalAccount").ToList();
        if (accounts.Count == 0)
            return null;
        if (!IsAdministrator(accounts[0]))
            return Child(accounts[0], "Name");

        foreach (var logon in document.Descendants().Where(e => e.Name.LocalName == "AutoLogon"
            && !string.Equals(Child(e, "Enabled"), "false", StringComparison.OrdinalIgnoreCase)))
        {
            var user = Child(logon, "Username");
            if (accounts.FirstOrDefault(a => string.Equals(Child(a, "Name"), user, StringComparison.OrdinalIgnoreCase)) is { } account
                && !IsAdministrator(account))
            {
                return user;
            }
        }

        return null;
    }

    private OperationResult ValidateAdkEnvironment(
        WinPeEnvironmentStatus env,
        WinPeOutputTarget target,
        bool bootWithoutPrompt)
    {
        if (!env.IsReady
            || string.IsNullOrWhiteSpace(env.KitsRoot)
            || string.IsNullOrWhiteSpace(env.DeploymentTools.Path)
            || string.IsNullOrWhiteSpace(env.WinPeAddon.Path))
        {
            return OperationResult.Fail(
                OperationErrorCode.ProviderUnavailable,
                env.Message ?? "O ambiente Windows ADK / WinPE não está pronto.");
        }

        if (!_fileSystem.FileExists(env.DeploymentTools.Path))
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"dism.exe não encontrado em '{env.DeploymentTools.Path}'.");

        if (!_fileSystem.FileExists(env.WinPeAddon.Path))
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"winpe.wim não encontrado em '{env.WinPeAddon.Path}'.");

        var uefiBoot = Path.Combine(
            env.KitsRoot,
            "Assessment and Deployment Kit",
            "Windows Preinstallation Environment",
            "amd64",
            "Media",
            "EFI",
            "Boot",
            "bootx64.efi");
        if (!_fileSystem.FileExists(uefiBoot))
            return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"Estrutura UEFI do ADK incompleta ('{uefiBoot}' ausente).");

        if (target == WinPeOutputTarget.Iso)
        {
            var oscdimgDir = Path.Combine(
                env.KitsRoot,
                "Assessment and Deployment Kit",
                "Deployment Tools",
                "amd64",
                "Oscdimg");
            var oscdimgExe = Path.Combine(oscdimgDir, "oscdimg.exe");
            var etfsboot = Path.Combine(oscdimgDir, "etfsboot.com");
            var efisysName = bootWithoutPrompt ? "efisys_noprompt.bin" : "efisys.bin";
            var efisys = Path.Combine(oscdimgDir, efisysName);

            if (!_fileSystem.FileExists(oscdimgExe))
                return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"oscdimg.exe não encontrado em '{oscdimgExe}'.");
            if (!_fileSystem.FileExists(etfsboot))
                return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"etfsboot.com não encontrado em '{etfsboot}'.");
            if (!_fileSystem.FileExists(efisys))
                return OperationResult.Fail(OperationErrorCode.ProviderUnavailable, $"'{efisysName}' não encontrado em '{efisys}'.");
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult> PreValidateUsbTargetAsync(
        WinPeUsbTarget usb,
        string stagingDir,
        CancellationToken cancellationToken)
    {
        var listResult = await _usbMediaCreator.ListCandidatesAsync(
            allowLargeDisk: usb.AllowLargeDisk,
            mediaDirectory: stagingDir,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!listResult.IsSuccess || listResult.Value is null)
        {
            return OperationResult.Fail(
                listResult.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : listResult.ErrorCode,
                listResult.Message ?? "Falha ao listar discos USB candidatos.");
        }

        var matches = listResult.Value.Where(c => c.DiskNumber == usb.DiskNumber).ToList();
        if (matches.Count == 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Disco USB {usb.DiskNumber} não encontrado.");
        if (matches.Count > 1)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Inventário inconsistente: o disco {usb.DiskNumber} apareceu mais de uma vez.");

        var candidate = matches[0];
        if (!candidate.IsEligible)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Disco {usb.DiskNumber} recusado por segurança: {candidate.RejectionReason}");
        }

        if (candidate.SizeBytes != usb.ExpectedSizeBytes)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Identidade do disco {usb.DiskNumber} divergiu no tamanho (esperado {usb.ExpectedSizeBytes}, obtido {candidate.SizeBytes}).");
        }

        if (!string.Equals(NormalizeIdentity(candidate.Model), NormalizeIdentity(usb.ExpectedModel), StringComparison.Ordinal))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Identidade do disco {usb.DiskNumber} divergiu no modelo.");
        }

        if (!string.Equals(NormalizeIdentity(candidate.SerialNumber), NormalizeIdentity(usb.ExpectedSerial), StringComparison.Ordinal))
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Identidade do disco {usb.DiskNumber} divergiu no número de série.");
        }

        return OperationResult.Ok();
    }

    private static IProgress<OperationProgress>? ScaleProgress(
        IProgress<OperationProgress>? target,
        string fallbackStage,
        double startPercent,
        double endPercent)
    {
        if (target is null)
            return null;

        return new ScaledProgress(target, fallbackStage, startPercent, endPercent);
    }

    private sealed class ScaledProgress(
        IProgress<OperationProgress> target,
        string fallbackStage,
        double startPercent,
        double endPercent) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            var clamped = value.Percentage is { } pct
                ? Math.Clamp(pct, 0.0, 100.0)
                : 0.0;
            var scaled = startPercent + ((endPercent - startPercent) * clamped / 100.0);
            target.Report(value with
            {
                Stage = string.IsNullOrWhiteSpace(value.Stage) ? fallbackStage : value.Stage,
                Percentage = Math.Round(scaled, 1),
            });
        }
    }

    private static string NormalizeIdentity(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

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

    private static bool IsPathInsideOrEqual(string candidatePath, string parentDirectory)
    {
        var fullCandidate = NormalizeDirectoryPath(candidatePath);
        var fullParent = NormalizeDirectoryPath(parentDirectory);
        if (string.Equals(fullCandidate, fullParent, StringComparison.OrdinalIgnoreCase))
            return true;

        var parentWithSep = fullParent + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static OperationResult<WinPeAutonomousMediaGenerationResult> PropagateFailure(
        OperationResult failed,
        string fallbackMessage) =>
        new(
            failed.Status == OperationStatus.Success ? OperationStatus.Failed : failed.Status,
            default,
            failed.ErrorCode == OperationErrorCode.None ? OperationErrorCode.Unknown : failed.ErrorCode,
            failed.Message ?? fallbackMessage,
            failed.NativeExitCode);

    private OperationResult ValidateStorageAndFileSystem(
        WinPeOutputTarget target,
        string protectedRoot,
        string? normalizedIsoPath,
        string? normalizedFolderOutput,
        WinPeUsbTarget? usb,
        long imageSizeBytes)
    {
        var requiredBytes = imageSizeBytes + EstimatedWinPeOverheadBytes;

        if (_volumeProbe(protectedRoot) is { } workVol && workVol.FreeBytes < requiredBytes)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"Espaço livre insuficiente em '{Path.GetPathRoot(protectedRoot)}' para montar a mídia com a imagem ({FormatGib(requiredBytes)} necessários, {FormatGib(workVol.FreeBytes)} disponíveis).");
        }

        switch (target)
        {
            case WinPeOutputTarget.Folder when !string.IsNullOrWhiteSpace(normalizedFolderOutput):
                if (_volumeProbe(normalizedFolderOutput) is { } folderVol)
                {
                    if (imageSizeBytes >= Fat32LimitBytes && IsFatFormat(folderVol.DriveFormat))
                    {
                        return OperationResult.Fail(
                            OperationErrorCode.InvalidArgument,
                            $"A unidade de destino ('{folderVol.DriveFormat}') não suporta arquivos de 4 GB ou mais. Escolha uma pasta em unidade NTFS ou exFAT.");
                    }

                    if (folderVol.FreeBytes < requiredBytes)
                    {
                        return OperationResult.Fail(
                            OperationErrorCode.Unknown,
                            $"Espaço livre insuficiente na pasta de destino ({FormatGib(requiredBytes)} necessários, {FormatGib(folderVol.FreeBytes)} disponíveis).");
                    }
                }
                break;

            case WinPeOutputTarget.Iso when !string.IsNullOrWhiteSpace(normalizedIsoPath):
                if (_volumeProbe(normalizedIsoPath) is { } isoVol)
                {
                    if (requiredBytes >= Fat32LimitBytes && IsFatFormat(isoVol.DriveFormat))
                    {
                        return OperationResult.Fail(
                            OperationErrorCode.InvalidArgument,
                            $"A unidade onde a ISO seria salva ('{isoVol.DriveFormat}') não suporta arquivos de 4 GB ou mais. Escolha uma unidade NTFS ou exFAT.");
                    }

                    if (isoVol.FreeBytes < requiredBytes)
                    {
                        return OperationResult.Fail(
                            OperationErrorCode.Unknown,
                            $"Espaço livre insuficiente para gerar a imagem ISO ({FormatGib(requiredBytes)} necessários, {FormatGib(isoVol.FreeBytes)} disponíveis).");
                    }
                }
                break;

            case WinPeOutputTarget.UsbDualPartition when usb is not null:
                var availableNtfsBytes = usb.ExpectedSizeBytes - WinPeUsbMediaCreator.Fat32PartitionSizeBytes - WinPeUsbMediaCreator.NtfsOverheadMarginBytes;
                if (availableNtfsBytes < imageSizeBytes)
                {
                    return OperationResult.Fail(
                        OperationErrorCode.InvalidArgument,
                        $"O pendrive selecionado não comporta a imagem do Windows ({FormatGib(imageSizeBytes)} na partição NTFS, mas apenas {FormatGib(Math.Max(0, availableNtfsBytes))} disponíveis). Use um pendrive maior.");
                }
                break;
        }

        return OperationResult.Ok();
    }

    private static bool IsFatFormat(string? format) =>
        !string.IsNullOrWhiteSpace(format)
        && (format.Equals("FAT32", StringComparison.OrdinalIgnoreCase)
            || format.Equals("FAT", StringComparison.OrdinalIgnoreCase));

    private static string FormatGib(long bytes) =>
        $"{bytes / (1024.0 * 1024.0 * 1024.0):0.0} GB";

    private static (long FreeBytes, string? DriveFormat)? ProbeVolumeDefault(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is not [_, ':', ..])
                return null;
            var info = new DriveInfo(root);
            return info.IsReady ? (info.AvailableFreeSpace, info.DriveFormat) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static OperationResult<WinPeAutonomousMediaGenerationResult> Fail(
        OperationErrorCode code,
        string message,
        int? exitCode = null) =>
        OperationResults.Fail<WinPeAutonomousMediaGenerationResult>(code, message, exitCode);
}
