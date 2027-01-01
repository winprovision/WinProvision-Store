using System.Globalization;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Network;

namespace WinProvision.Extensions.WinPe.Agent;

/// <summary>
/// Orquestrador principal do <c>winpe-agent.exe</c>. Executa as etapas estritamente na ordem:
/// trava de reinstalação repetida → carregar/validar config → rede/relógio → identificar/localizar imagem →
/// sondar/selecionar discos → coletar partições reais do disco do SO → detectar retomada →
/// FFU (se ligado) → planejar → contagem regressiva cancelável → executar → pós-aplicação → reiniciar conforme config.
/// Em modo <c>--dry-run</c>, realiza apenas leituras, imprime o plano e não altera nada.
/// </summary>
public sealed class WinPeAgentOrchestrator
{
    private static readonly TimeSpan PeSetupToolTimeout = TimeSpan.FromMinutes(2);

    private readonly IWinPeRuntimeEnvironment _environment;
    private readonly WinPeConfigLoader _configLoader;
    private readonly IWinPeDiskProbe _diskProbe;
    private readonly IWinPeOsPartitionCollector _partitionCollector;
    private readonly WinPeStageRecoveryDetector _stageRecoveryDetector;
    private readonly IWinPeFfuBackupService _ffuBackupService;
    private readonly IWinPeImageApplier _imageApplier;
    private readonly IWinPeCountdownGuard _countdownGuard;
    private readonly IWinPePostApplyService _postApplyService;
    private readonly IWinPePowerActionService _powerActionService;
    private readonly IProcessRunner _processRunner;
    private readonly IWinPePartitionFileSystem _partitionFileSystem;
    private readonly IWinPeConsole _console;
    private readonly TimeProvider _timeProvider;
    private readonly Func<WinPeAutonomousConfig, bool, IProgress<OperationProgress>, Task<OperationResult<WinPeNetworkCheckResult>>> _networkVerifier;
    private readonly Func<WinPeAutonomousConfig, CancellationToken, Task<OperationResult<WindowsImage>>> _downloadImageIdentifier;
    private readonly Func<WinPeAutonomousConfig, IWindowsImageDownloader?> _downloaderFactory;
    private readonly WinPeLocalImageLocator _localImageLocator;
    private readonly IWinPeGptLayoutEditor? _gptLayoutEditor;
    private readonly Action<string>? _onStageStarted;
    private readonly IWinPeInteractiveSession? _interactive;
    private readonly WinPeAgentObserver? _observer;
    private readonly Func<WinPeAutonomousConfig, WindowsReleaseInfo, CancellationToken, Task<OperationResult<IReadOnlyList<WindowsImage>>>>? _catalogLoader;

    public WinPeAgentOrchestrator(
        IWinPeRuntimeEnvironment environment,
        WinPeConfigLoader configLoader,
        IWinPeDiskProbe diskProbe,
        IWinPeOsPartitionCollector partitionCollector,
        WinPeStageRecoveryDetector stageRecoveryDetector,
        IWinPeFfuBackupService ffuBackupService,
        IWinPeImageApplier imageApplier,
        IWinPeCountdownGuard countdownGuard,
        IWinPePostApplyService postApplyService,
        IWinPePowerActionService powerActionService,
        IProcessRunner processRunner,
        IWinPePartitionFileSystem partitionFileSystem,
        Func<WinPeAutonomousConfig, bool, IProgress<OperationProgress>, Task<OperationResult<WinPeNetworkCheckResult>>> networkVerifier,
        Func<WinPeAutonomousConfig, CancellationToken, Task<OperationResult<WindowsImage>>> downloadImageIdentifier,
        Func<WinPeAutonomousConfig, IWindowsImageDownloader?> downloaderFactory,
        WinPeLocalImageLocator? localImageLocator = null,
        IWinPeGptLayoutEditor? gptLayoutEditor = null,
        IWinPeConsole? console = null,
        TimeProvider? timeProvider = null,
        Action<string>? onStageStarted = null,
        IWinPeInteractiveSession? interactiveSession = null,
        WinPeAgentObserver? observer = null,
        Func<WinPeAutonomousConfig, WindowsReleaseInfo, CancellationToken, Task<OperationResult<IReadOnlyList<WindowsImage>>>>? catalogLoader = null)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
        _diskProbe = diskProbe ?? throw new ArgumentNullException(nameof(diskProbe));
        _partitionCollector = partitionCollector ?? throw new ArgumentNullException(nameof(partitionCollector));
        _stageRecoveryDetector = stageRecoveryDetector ?? throw new ArgumentNullException(nameof(stageRecoveryDetector));
        _ffuBackupService = ffuBackupService ?? throw new ArgumentNullException(nameof(ffuBackupService));
        _imageApplier = imageApplier ?? throw new ArgumentNullException(nameof(imageApplier));
        _countdownGuard = countdownGuard ?? throw new ArgumentNullException(nameof(countdownGuard));
        _postApplyService = postApplyService ?? throw new ArgumentNullException(nameof(postApplyService));
        _powerActionService = powerActionService ?? throw new ArgumentNullException(nameof(powerActionService));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _partitionFileSystem = partitionFileSystem ?? throw new ArgumentNullException(nameof(partitionFileSystem));
        _networkVerifier = networkVerifier ?? throw new ArgumentNullException(nameof(networkVerifier));
        _downloadImageIdentifier = downloadImageIdentifier ?? throw new ArgumentNullException(nameof(downloadImageIdentifier));
        _downloaderFactory = downloaderFactory ?? throw new ArgumentNullException(nameof(downloaderFactory));
        _localImageLocator = localImageLocator ?? new WinPeLocalImageLocator();
        _gptLayoutEditor = gptLayoutEditor;
        _console = console ?? SystemWinPeConsole.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onStageStarted = onStageStarted;
        _interactive = interactiveSession;
        _observer = observer;
        _catalogLoader = catalogLoader;
    }

    /// <summary>Escreve a escolha da tela de sistema na configuração efetiva.</summary>
    private static WinPeAutonomousConfig ApplySystemChoice(
        WinPeAutonomousConfig config,
        WinPeSystemChoice choice,
        WindowsReleaseCatalogDocument releaseCatalog)
    {
        if (choice.Source == WinPeImageSource.DownloadEsd)
        {
            var matched = WindowsReleaseCatalog.FindById(releaseCatalog, choice.ReleaseId);
            return config with
            {
                // Mídia gravada para imagem local pode trazer o teste de rede desligado; com download ele é obrigatório.
                Network = config.Network with { TestBeforeFormat = true },
                Image = config.Image with
                {
                    Source = choice.Source,
                    Download = config.Image.Download with
                    {
                        ReleaseId = matched?.Id ?? choice.ReleaseId,
                        ReleaseLabel = matched?.DisplayName ?? config.Image.Download.ReleaseLabel,
                        CatalogUrl = matched?.CatalogUrl ?? config.Image.Download.CatalogUrl,
                        CatalogFormat = matched?.CatalogFormat ?? config.Image.Download.CatalogFormat,
                        LanguageCode = choice.LanguageCode,
                        EditionId = choice.EditionId,
                    },
                },
            };
        }

        return config with
        {
            Image = config.Image with
            {
                Source = choice.Source,
                // Sem identificador na imagem, o índice sozinho escolhe.
                Local = config.Image.Local with
                {
                    EditionId = choice.EditionId.Length == 0 ? null : choice.EditionId,
                    EditionIndex = choice.EditionIndex,
                },
            },
        };
    }

    private bool MediaHasFolder(string mediaRoot, string? relativePath) =>
        !string.IsNullOrWhiteSpace(relativePath)
        && _partitionFileSystem.DirectoryExists(Path.Combine(mediaRoot, relativePath.Replace('/', '\\')));

    /// <summary>Aplica os extras; <paramref name="media"/> guarda o que a mídia oferece, para poder remarcar.</summary>
    private static WinPeAutonomousConfig ApplyExtrasChoice(WinPeAutonomousConfig config, WinPeAutonomousConfig media, WinPeExtrasChoice choice) =>
        config with
        {
            Ffu = config.Ffu with { Enabled = choice.FfuBackup && media.Ffu.Enabled },
            AnswerFile = config.AnswerFile with { Mode = choice.AnswerFile ? media.AnswerFile.Mode : WinPeAnswerFileMode.None },
            Oem = config.Oem with { Enabled = choice.Oem },
            Drivers = config.Drivers with { RelativePath = choice.Drivers ? media.Drivers.RelativePath : string.Empty },
            Behavior = config.Behavior with { PostInstallAction = choice.FinalAction },
        };

    /// <summary>O que a pessoa precisa saber do disco depois de uma falha, em uma frase.</summary>
    private static string DescribeDiskState(bool executionStarted, WinPePartitionExecutionResult? execution)
    {
        if (!executionStarted)
            return "Esta tentativa não alterou nenhum disco.";
        if (execution is null)
            return "Não foi possível confirmar o estado do disco.";

        var state = execution.FinalOsDiskState switch
        {
            WinPeDiskExecutionState.Intact => "O disco do Windows não foi alterado.",
            WinPeDiskExecutionState.DownloadingToExistingVolume => "As partições não foram alteradas; a imagem estava sendo baixada no disco.",
            WinPeDiskExecutionState.StagePartitionCreated or WinPeDiskExecutionState.StageImageVerified =>
                "Uma partição temporária foi criada para a imagem; o sistema anterior ainda não foi apagado.",
            WinPeDiskExecutionState.PartitionsWipedStagePreserved =>
                "O disco foi apagado. A imagem baixada está preservada: tentar de novo não baixa outra vez.",
            WinPeDiskExecutionState.OsLayoutCreated => "O disco foi apagado e particionado, mas o Windows não foi instalado.",
            WinPeDiskExecutionState.WipedAwaitingDownload => "O disco foi apagado e a imagem ainda não foi baixada.",
            _ => "O Windows foi copiado para o disco, mas a instalação não terminou: o computador pode não iniciar.",
        };

        return execution.DiskStates.Count > 1 && execution.DiskStates.Values.Count(s => s != WinPeDiskExecutionState.Intact) > 1
            ? $"{state} Discos de dados também foram apagados."
            : state;
    }

    public async Task<WinPeAgentRunResult> RunAsync(
        WinPeAgentOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var logDir = string.IsNullOrWhiteSpace(options.LogDirectory)
            ? _environment.DefaultLogDirectory
            : options.LogDirectory;
        var logger = new WinPeAgentLogger(logDir, _partitionFileSystem, _console, _timeProvider);
        var warnings = new List<string>();
        WinPeLoadedMediaConfig? loadedConfig = null;
        WinPeDiskSelectionPlan? diskPlan = null;
        WinPePartitionPlan? partitionPlan = null;
        WinPeFfuBackupResult? ffuResult = null;
        WinPePartitionExecutionResult? partitionExecResult = null;
        WinPePostApplyResult? postApplyResult = null;
        var windowsVolumeReady = false;
        var executionStarted = false;
        string? failureReason = null;

        async Task<WinPeAgentRunResult> FailAsync(string stage, string message, int exitCode = 1)
        {
            var sanitized = logger.Sanitize(message);
            logger.Error(stage, sanitized);
            logger.Error("agent.abort", "Execução interrompida por erro. O computador NÃO será reiniciado automaticamente.");
            logger.Flush();

            string? copiedWinLog = null;
            if (!options.DryRun && windowsVolumeReady)
            {
                copiedWinLog = await logger.CopyLogsToWindowsAsync(
                    WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
                    _environment.DismLogPath,
                    CancellationToken.None).ConfigureAwait(false);
            }

            if (!options.DryRun && loadedConfig?.Config.Behavior.LogToMedia == true)
            {
                await logger.CopyLogsToMediaAsync(loadedConfig.MediaRoot, _environment.DismLogPath, CancellationToken.None).ConfigureAwait(false);
            }

            return new WinPeAgentRunResult(
                Succeeded: false,
                DryRun: options.DryRun,
                ExitCode: exitCode,
                Message: sanitized,
                LoadedConfig: loadedConfig,
                DiskPlan: diskPlan,
                PartitionPlan: partitionPlan,
                FfuResult: ffuResult,
                PartitionExecution: partitionExecResult,
                PostApply: postApplyResult,
                ExecutedPowerAction: null,
                Warnings: warnings,
                LogFilePath: logger.TextLogPath,
                CopiedWindowsLogPath: copiedWinLog,
                Reason: failureReason ?? sanitized,
                DiskState: options.DryRun ? null : DescribeDiskState(executionStarted, partitionExecResult));
        }

        void MarkStage(string stage) => _onStageStarted?.Invoke(stage);

        try
        {
            logger.Info("agent.start", options.DryRun
                ? "WinProvision PE Agent iniciado em modo --dry-run (somente validação; nenhuma alteração será feita)."
                : "WinProvision PE Agent iniciado.");

            // 0. Trava contra execução acidental fora do Windows PE (no Windows normal).
            if (!options.DryRun && !_environment.IsWinPe)
            {
                return await FailAsync(
                    "guard.winpe",
                    "Execução recusada: winpe-agent.exe só pode executar alterações dentro do Windows PE. Use --dry-run para validar fora do WinPE.",
                    exitCode: 2).ConfigureAwait(false);
            }

            if (options.DryRun && !_environment.IsWinPe)
            {
                var warn = "Aviso: executando --dry-run fora do Windows PE (apenas validação de leitura).";
                warnings.Add(warn);
                logger.Warn("guard.winpe", warn);
            }

            // 1. Trava inicial de reinstalação repetida (coleta prévia de volumes) + Carregar e validar configuração.
            MarkStage("repeat-install-guard");
            var mountedRoots = _environment.GetMountedVolumeRoots();

            MarkStage("load-config");
            var configResult = await _configLoader.LoadAsync(
                mountedRoots,
                options.ExplicitConfigPath,
                cancellationToken).ConfigureAwait(false);

            if (!configResult.IsSuccess || configResult.Value is null)
            {
                // Sem config válida, nada acontece.
                return await FailAsync(
                    "config.load",
                    configResult.Message ?? "Configuração winpe-config.json ausente ou inválida. Nenhuma ação foi executada.",
                    exitCode: 3).ConfigureAwait(false);
            }

            loadedConfig = configResult.Value;
            var config = loadedConfig.Config;
            logger.RegisterConfigSecrets(config);
            _observer?.ConfigLoaded?.Invoke(loadedConfig);
            foreach (var w in loadedConfig.Warnings)
            {
                warnings.Add(w);
                logger.Warn("config.validate", w);
            }

            logger.Info("config.loaded", $"Configuração validada (mediaId={config.MediaId}, origem={config.Image.Source}, mídia='{loadedConfig.MediaRoot}').");

            var interactive = config.Mode == WinPeExecutionMode.Interactive && !options.DryRun;
            if (interactive && _interactive is null)
            {
                return await FailAsync(
                    "interactive",
                    "Modo interativo sem um console para perguntar. Nenhuma ação foi executada.",
                    exitCode: 3).ConfigureAwait(false);
            }

            // Verifica trava de reinstalação repetida nos volumes montados logo após conhecer mediaId (antes de rede/imagem/FFU/disco).
            // No interativo ela não encerra: vira aviso no disco e exige a confirmação digitada.
            var earlyRepeatCheck = CheckRepeatInstallOnVolumes(mountedRoots, loadedConfig.MediaRoot, config);
            if (!earlyRepeatCheck.IsSuccess)
            {
                if (!interactive)
                    return await FailAsync(
                        "guard.repeat",
                        $"Reinstalação bloqueada: {char.ToLowerInvariant(earlyRepeatCheck.Message![0])}{earlyRepeatCheck.Message[1..]} Remova o pendrive e reinicie.",
                        exitCode: 4).ConfigureAwait(false);

                warnings.Add(earlyRepeatCheck.Message!);
                logger.Warn("guard.repeat", earlyRepeatCheck.Message!);
            }

            // No interativo há uma pessoa decidindo e confirmando: a trava de disco vazio vale só para o autônomo.
            if (interactive)
                config = config with { Disk = config.Disk with { RequireEmptyDisk = false } };

            // Drivers vêm antes da rede e da sondagem de discos; no interativo carregam enquanto a pessoa escolhe.
            List<string> prepareWarnings = [];
            var prepare = options.DryRun
                ? Task.CompletedTask
                : PrepareWinPeSessionAsync(config, loadedConfig.MediaRoot, logger, prepareWarnings, cancellationToken);

            async Task AwaitSessionAsync()
            {
                await prepare.ConfigureAwait(false);
                warnings.AddRange(prepareWarnings);
                prepareWarnings.Clear();
            }

            if (!options.DryRun && !interactive)
            {
                MarkStage("prepare-session");
                await AwaitSessionAsync().ConfigureAwait(false);
            }

            // 2. Rede e relógio (antes de qualquer alteração em disco/partição).
            var networkVerified = false;
            var networkMarked = false;
            List<string> networkWarnings = [];
            // Sem using: a verificação em segundo plano pode terminar depois do agente.
            var networkGate = new SemaphoreSlim(1, 1);

            // Uma vez só; a tela de sistema, o agente e o segundo plano podem pedir ao mesmo tempo.
            async Task<OperationResult> EnsureNetworkAsync(bool background = false)
            {
                if (background)
                {
                    await prepare.ConfigureAwait(false);
                }
                else
                {
                    await AwaitSessionAsync().ConfigureAwait(false);
                    if (!networkVerified || !networkMarked)
                    {
                        networkMarked = true;
                        MarkStage("network-and-clock");
                    }
                }

                await networkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (networkVerified)
                    {
                        if (!background)
                        {
                            warnings.AddRange(networkWarnings);
                            networkWarnings.Clear();
                        }

                        return OperationResult.Ok();
                    }

                    _observer?.Startup?.Invoke(new WinPeStartupStatus(WinPeStartupPart.Network, WinPeStartupState.Running));
                    logger.Info("network", "Verificando rede e sincronizando relógio...");
                    var netProgress = new Progress<OperationProgress>(p =>
                    {
                        _observer?.Progress?.Invoke(p);
                        if (!string.IsNullOrWhiteSpace(p.Message))
                            logger.Info(p.Stage, p.Message);
                    });
                    var netResult = await _networkVerifier(config, options.DryRun, netProgress).ConfigureAwait(false);
                    if (!netResult.IsSuccess || netResult.Value is null)
                    {
                        _observer?.Startup?.Invoke(new WinPeStartupStatus(WinPeStartupPart.Network, WinPeStartupState.Failed));
                        return OperationResult.Fail(
                            OperationErrorCode.NetworkUnavailable,
                            netResult.Message ?? "Falha na verificação de rede antes da formatação.");
                    }

                    networkVerified = true;
                    if (netResult.Value.Warnings is not null)
                    {
                        foreach (var w in netResult.Value.Warnings)
                        {
                            networkWarnings.Add(w);
                            logger.Warn("network", w);
                        }
                    }

                    if (netResult.Value.ClockSync is { Adjusted: true } clk)
                    {
                        logger.Info("clock", $"Relógio ajustado via {clk.Source} (desvio {clk.Drift}).");
                    }

                    if (!background)
                    {
                        warnings.AddRange(networkWarnings);
                        networkWarnings.Clear();
                    }

                    _observer?.Startup?.Invoke(new WinPeStartupStatus(WinPeStartupPart.Network, WinPeStartupState.Ready));
                    return OperationResult.Ok();
                }
                finally
                {
                    networkGate.Release();
                }
            }

            // No interativo a origem ainda pode mudar: sem rede, a imagem local continua disponível.
            var needsNetwork = (!interactive && (config.Image.Source == WinPeImageSource.DownloadEsd || config.Network.TestBeforeFormat))
                || (config.Ffu.Enabled && config.Ffu.Destination.Mode == WinPeFfuDestinationMode.NetworkShare);

            if (needsNetwork && await EnsureNetworkAsync().ConfigureAwait(false) is { IsSuccess: false } networkFailure)
                return await FailAsync("network", networkFailure.Message!, exitCode: 5).ConfigureAwait(false);

            // Mídia de download vai precisar de rede; a de imagem local continua sem esperar por ela.
            if (interactive && config.Image.Source == WinPeImageSource.DownloadEsd)
                _ = EnsureNetworkAsync(background: true);

            // 3 a 8. Imagem, disco e plano. No interativo dá para voltar e atualizar os discos até a confirmação.
            WindowsImage? downloadImage = null;
            WinPeLocalImageMatch? localImage = null;
            WinPeDiskProbeSnapshot snapshot;
            string? ffuDestRoot;
            var askSystem = true;
            string? diskError = null;

            // Devolve um resultado apenas quando o backup falha.
            async Task<WinPeAgentRunResult?> BackupAsync(WinPeDiskProbeSnapshot current, string? externalRoot)
            {
                if (!config.Ffu.Enabled)
                    return null;

                MarkStage("ffu-backup");
                if (options.DryRun)
                {
                    logger.Info("ffu.dryrun", $"[DRY-RUN] Backup FFU habilitado (destino={config.Ffu.Destination.Mode}, compressão={config.Ffu.Compress}); não executado em modo somente leitura.");
                    return null;
                }

                if (options.SkipFfuBackup)
                {
                    logger.Info("ffu", "Backup FFU já feito na tentativa anterior; não será repetido.");
                    return null;
                }

                logger.Info("ffu", $"Iniciando backup FFU do Disco {diskPlan!.OsDisk.DiskNumber} antes de alterar partições...");
                var ffuReq = new WinPeFfuBackupRequest(
                    Config: config,
                    Snapshot: current,
                    DiskPlan: diskPlan,
                    ExternalDestinationRoot: config.Ffu.Destination.Mode == WinPeFfuDestinationMode.ExternalDrive ? externalRoot : null);

                var ffuProgress = new Progress<OperationProgress>(p =>
                {
                    _observer?.Progress?.Invoke(p);
                    if (!string.IsNullOrWhiteSpace(p.Message))
                        logger.Info(p.Stage, p.Message);
                });

                var ffuCall = await _ffuBackupService.CaptureAsync(ffuReq, ffuProgress, cancellationToken).ConfigureAwait(false);
                ffuResult = ffuCall.Value;
                if (ffuResult?.Warnings is not null)
                {
                    foreach (var w in ffuResult.Warnings)
                    {
                        warnings.Add(w);
                        logger.Warn("ffu", w);
                    }
                }

                return ffuCall.IsSuccess
                    ? null
                    : await FailAsync(
                        "ffu",
                        ffuCall.Message ?? "Backup FFU falhou e abortou a instalação antes de alterar discos.",
                        exitCode: 10).ConfigureAwait(false);
            }

            // O que a mídia oferece, antes de qualquer escolha na tela de extras.
            var media = config;
            var hasOem = MediaHasFolder(loadedConfig.MediaRoot, media.Oem.RelativePath);
            var hasDrivers = MediaHasFolder(loadedConfig.MediaRoot, media.Drivers.RelativePath);
            WinPeDiskAnswer? keptDisk = null;
            string? systemError = null;
            OperationResult<WinPeLocalImageMatch>? localLookup = null;
            IReadOnlyList<WinPeImageEdition>? localEditions = null;

            async Task<OperationResult<WinPeLocalImageMatch>> LocateLocalAsync()
            {
                logger.Info("image.local", "Localizando imagem local (.wim/.esd/.swm)...");
                var candidateRoots = mountedRoots
                    .Where(r => !string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), "X:\\", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return await _localImageLocator.LocateAsync(candidateRoots, config.Image.Local, cancellationToken).ConfigureAwait(false);
            }

            async Task<OperationResult<IReadOnlyList<WindowsImage>>> LoadCatalogAsync(WindowsReleaseInfo release, CancellationToken token)
            {
                var network = await EnsureNetworkAsync().ConfigureAwait(false);
                if (!network.IsSuccess)
                    return OperationResults.Fail<IReadOnlyList<WindowsImage>>(network.ErrorCode, network.Message!);

                return _catalogLoader is null
                    ? OperationResults.Fail<IReadOnlyList<WindowsImage>>(OperationErrorCode.NotSupported, "Catálogo indisponível.")
                    : await _catalogLoader(config, release, token).ConfigureAwait(false);
            }

            var releaseCatalog = WindowsReleaseCatalog.LoadFromMediaOrEmbedded(loadedConfig.MediaRoot);

            while (true)
            {
                if (askSystem)
                {
                    if (interactive)
                    {
                        if (localLookup is null)
                        {
                            localLookup = await LocateLocalAsync().ConfigureAwait(false);
                            if (localLookup.Value is { } found)
                            {
                                var listed = await _imageApplier.ListEditionsAsync(found.ImagePath, cancellationToken).ConfigureAwait(false);
                                localEditions = listed.Value;
                                if (!listed.IsSuccess)
                                    logger.Warn("image.local", listed.Message ?? "Não foi possível listar as edições da imagem local.");
                            }
                            else
                            {
                                logger.Info("image.local", localLookup.Message ?? "Nenhuma imagem local.");
                            }
                        }

                        var fromMedia = config.Image.Source == WinPeImageSource.LocalMedia;
                        var answer = await _interactive!.AskSystemAsync(
                            new WinPeSystemQuestion(
                                new WinPeSystemChoice(
                                    config.Image.Source,
                                    config.Image.Download.ReleaseId,
                                    config.Image.Download.LanguageCode,
                                    (fromMedia ? config.Image.Local.EditionId : config.Image.Download.EditionId) ?? string.Empty,
                                    fromMedia ? config.Image.Local.EditionIndex : null),
                                LoadCatalogAsync,
                                releaseCatalog.Releases,
                                localLookup.Value?.FileName,
                                localEditions,
                                systemError,
                                RestrictToMediaImage: fromMedia && localLookup.Value is not null),
                            cancellationToken).ConfigureAwait(false);
                        if (!answer.IsSuccess || answer.Value is null)
                            return await FailAsync("interactive.system", answer.Message ?? "Instalação cancelada pelo usuário.", exitCode: 130).ConfigureAwait(false);

                        systemError = null;
                        config = ApplySystemChoice(config, answer.Value, releaseCatalog);
                    }

                    MarkStage("identify-image");
                    downloadImage = null;
                    localImage = null;
                    if (config.Image.Source == WinPeImageSource.DownloadEsd)
                    {
                        var network = await EnsureNetworkAsync().ConfigureAwait(false);
                        if (!network.IsSuccess)
                        {
                            if (!interactive)
                                return await FailAsync("network", network.Message!, exitCode: 5).ConfigureAwait(false);

                            systemError = network.Message;
                            logger.Warn("network", systemError!);
                            continue;
                        }

                        logger.Info("image.catalog", $"Consultando catálogo oficial para {config.Image.Download.ReleaseLabel} ({config.Image.Download.LanguageCode}/{config.Image.Download.EditionId})...");
                        var imgResult = await _downloadImageIdentifier(config, cancellationToken).ConfigureAwait(false);
                        if (!imgResult.IsSuccess || imgResult.Value is null)
                        {
                            if (interactive)
                            {
                                systemError = imgResult.Message ?? "Edição não encontrada no catálogo. Escolha outra.";
                                logger.Warn("image.catalog", systemError);
                                continue;
                            }

                            return await FailAsync(
                                "image.catalog",
                                imgResult.Message ?? "Não foi possível identificar a imagem do Windows no catálogo.",
                                exitCode: 6).ConfigureAwait(false);
                        }

                        downloadImage = imgResult.Value;
                        logger.Info("image.catalog", $"Imagem identificada: {downloadImage.FileName} ({FormatGiB(downloadImage.SizeBytes)}).");
                    }
                    else
                    {
                        var localResult = localLookup ?? await LocateLocalAsync().ConfigureAwait(false);
                        if (!localResult.IsSuccess || localResult.Value is null)
                        {
                            var message = localResult.Message ?? "Nenhuma imagem local compatível foi encontrada.";
                            if (interactive)
                            {
                                systemError = message;
                                logger.Warn("image.local", message);
                                continue;
                            }

                            return await FailAsync("image.local", message, exitCode: 6).ConfigureAwait(false);
                        }

                        localImage = localResult.Value;
                        logger.Info("image.local", $"Imagem local localizada: '{localImage.ImagePath}' ({FormatGiB(localImage.SizeBytes)}).");
                    }
                }

                askSystem = false;

                // 4. Sondar e selecionar discos. Sem os drivers, um disco NVMe ou RAID não apareceria.
                if (!prepare.IsCompleted)
                    MarkStage("prepare-session");
                await AwaitSessionAsync().ConfigureAwait(false);

                MarkStage("probe-and-select-disks");
                logger.Info("disk.probe", "Sondando discos físicos e volumes...");
                var probeResult = await _diskProbe.ProbeAsync(cancellationToken).ConfigureAwait(false);
                if (!probeResult.IsSuccess || probeResult.Value is null)
                {
                    return await FailAsync(
                        "disk.probe",
                        probeResult.Message ?? "Falha ao sondar os discos do computador.",
                        exitCode: 7).ConfigureAwait(false);
                }

                snapshot = probeResult.Value;
                var localImageRoot = localImage is not null ? WinPeDiskSelector.NormalizeVolumeRoot(localImage.ImagePath) : null;
                // O destino do backup fica protegido mesmo com o backup desmarcado nos extras.
                ffuDestRoot = ResolveExternalFfuRoot(
                    config with { Ffu = config.Ffu with { Enabled = media.Ffu.Enabled } }, loadedConfig.MediaRoot, snapshot);

                var selectionContext = new WinPeDiskSelectionContext(
                    ConfigMediaRoot: loadedConfig.MediaRoot,
                    LocalImageSourceRoot: localImageRoot,
                    FfuDestinationRoot: ffuDestRoot);

                var selectResult = WinPeDiskSelector.Select(snapshot, config.Disk, selectionContext);
                if (interactive)
                {
                    var diskOptions = DescribeDisks(snapshot, config, selectionContext);
                    if (diskError is null && !diskOptions.Any(o => o.Selectable))
                        diskError = "Nenhum disco pode receber o Windows neste computador.";

                    // Ao voltar da revisão, o disco já escolhido vale e a próxima tela são os extras.
                    var chosen = keptDisk;
                    keptDisk = null;
                    if (chosen is null)
                    {
                        var answer = await _interactive!.AskDiskAsync(
                            new WinPeDiskQuestion(
                                diskOptions,
                                config.Disk.WipeScope,
                                diskError,
                                CanGoBack: true),
                            cancellationToken).ConfigureAwait(false);
                        if (!answer.IsSuccess || answer.Value is null)
                            return await FailAsync("interactive.disk", answer.Message ?? "Instalação cancelada pelo usuário.", exitCode: 130).ConfigureAwait(false);

                        diskError = null;
                        if (answer.Value.Action != WinPeDiskAction.Choose)
                        {
                            askSystem = answer.Value.Action == WinPeDiskAction.Back;
                            continue;
                        }

                        chosen = answer.Value;
                    }

                    var chosenDisk = config.Disk with { WipeScope = chosen.WipeScope };
                    var chosenContext = selectionContext with { ChosenOsDiskNumber = chosen.OsDiskNumber };
                    selectResult = WinPeDiskSelector.Select(snapshot, chosenDisk, chosenContext);
                    if (!selectResult.IsSuccess)
                    {
                        diskError = selectResult.Message ?? "Escolha recusada.";
                        logger.Warn("disk.select", diskError);
                        continue;
                    }

                    config = config with { Disk = chosenDisk };
                    selectionContext = chosenContext;
                    keptDisk = chosen;
                }

                if (!selectResult.IsSuccess || selectResult.Value is null)
                {
                    return await FailAsync(
                        "disk.select",
                        selectResult.Message ?? "Não foi possível selecionar o disco alvo com segurança.",
                        exitCode: 8).ConfigureAwait(false);
                }

                diskPlan = selectResult.Value;
                logger.Info("disk.select", $"Disco do Windows selecionado: Disco {diskPlan.OsDisk.DiskNumber} ({diskPlan.OsDisk.Model}, {FormatGiB(diskPlan.OsDisk.SizeBytes)}).");

                // Reconfirma trava de reinstalação repetida especificamente no disco do SO selecionado.
                var osRepeat = WinPeRepeatInstallGuard.CheckDisk(
                    diskPlan.OsDisk,
                    config.MediaId,
                    config.Safety.BlockRepeatInstall,
                    path => _partitionFileSystem.ReadAllText(path));
                if (!osRepeat.IsSuccess)
                    return await FailAsync("guard.repeat", osRepeat.Message!, exitCode: 4).ConfigureAwait(false);
                if (osRepeat.Value is { IsBlocked: true } && !interactive)
                    return await FailAsync("guard.repeat", osRepeat.Value.Reason ?? "Reinstalação repetida bloqueada.", exitCode: 4).ConfigureAwait(false);

                if (interactive)
                {
                    var extras = await _interactive!.AskExtrasAsync(
                        new WinPeExtrasQuestion(
                            new WinPeExtrasChoice(
                                config.Ffu.Enabled,
                                config.AnswerFile.Mode != WinPeAnswerFileMode.None && loadedConfig.AnswerFilePath is not null,
                                config.Oem.Enabled && hasOem,
                                hasDrivers && !string.IsNullOrEmpty(config.Drivers.RelativePath),
                                config.Behavior.PostInstallAction),
                            media.Ffu.Enabled,
                            loadedConfig.AnswerFilePath is { } answerFile ? Path.GetFileName(answerFile) : null,
                            hasOem,
                            hasDrivers),
                        cancellationToken).ConfigureAwait(false);
                    if (!extras.IsSuccess || extras.Value is null)
                        return await FailAsync("interactive.extras", extras.Message ?? "Instalação cancelada pelo usuário.", exitCode: 130).ConfigureAwait(false);

                    config = ApplyExtrasChoice(config, media, extras.Value.Choice);
                    if (extras.Value.Back)
                    {
                        keptDisk = null;
                        continue;
                    }
                }

                // 5. Coletar partições reais do disco do SO.
                MarkStage("collect-os-partitions");
                logger.Info("disk.partitions", $"Coletando partições reais do Disco {diskPlan.OsDisk.DiskNumber}...");
                var collectResult = await _partitionCollector.CollectAsync(diskPlan.OsDisk, cancellationToken).ConfigureAwait(false);
                if (!collectResult.IsSuccess || collectResult.Value is null)
                {
                    if (interactive)
                    {
                        keptDisk = null;
                        diskError = collectResult.Message ?? "Falha ao ler as partições do disco.";
                        logger.Warn("disk.partitions", diskError);
                        continue;
                    }

                    return await FailAsync(
                        "disk.partitions",
                        collectResult.Message ?? "Falha ao coletar metadados das partições do disco do SO.",
                        exitCode: 9).ConfigureAwait(false);
                }

                var osPartitions = collectResult.Value;
                foreach (var w in osPartitions.Warnings)
                {
                    if (!warnings.Contains(w))
                        warnings.Add(w);
                    logger.Warn("disk.partitions", w);
                }

                // 6. Detectar retomada de WP_STAGE.
                MarkStage("detect-stage-recovery");
                WinPeStageRecoveryInfo? stageRecovery = null;
                if (config.Image.Source == WinPeImageSource.DownloadEsd
                    && config.Image.Download.Strategy == WinPeDownloadStrategy.StageOnTargetDisk)
                {
                    var recoveryResult = await _stageRecoveryDetector.DetectAsync(
                        diskPlan.OsDisk,
                        osPartitions.Partitions,
                        config.MediaId,
                        downloadImage,
                        cancellationToken).ConfigureAwait(false);

                    if (recoveryResult.IsSuccess && recoveryResult.Value is not null)
                    {
                        stageRecovery = recoveryResult.Value;
                        logger.Info("stage.recovery", $"Retomada detectada em WP_STAGE ({stageRecovery.ImageFilePath}).");
                    }
                    else if (recoveryResult.Message is { } reason)
                    {
                        if (!warnings.Contains(reason))
                            warnings.Add(reason);
                        logger.Warn("stage.recovery", reason);
                    }
                }

                // 7. Backup FFU (no interativo, só depois da confirmação).
                if (!interactive && await BackupAsync(snapshot, ffuDestRoot).ConfigureAwait(false) is { } backupFailure)
                    return backupFailure;

                // 8. Planejar particionamento e aplicação.
                MarkStage("plan");
                // No modo interativo a confirmação digitada substitui a contagem regressiva.
                if (interactive)
                    config = config with { Safety = config.Safety with { CountdownSeconds = 0 } };

                var planningContext = new WinPePartitionPlanningContext(
                    SelectionContext: selectionContext,
                    NetworkVerified: networkVerified,
                    DownloadImage: downloadImage,
                    LocalImage: localImage,
                    OsDiskExistingPartitions: osPartitions.Partitions,
                    StageRecovery: stageRecovery,
                    HasBitLockerOnOsDisk: osPartitions.HasBitLockerOnOsDisk);

                var planResult = WinPePartitionPlanner.Plan(snapshot, diskPlan, config, planningContext);
                if (!planResult.IsSuccess || planResult.Value is null)
                {
                    if (interactive)
                    {
                        keptDisk = null;
                        diskError = planResult.Message ?? "Não foi possível gerar um plano seguro para este disco.";
                        logger.Warn("plan", diskError);
                        continue;
                    }

                    return await FailAsync(
                        "plan",
                        planResult.Message ?? "Não foi possível gerar um plano de particionamento seguro.",
                        exitCode: 11).ConfigureAwait(false);
                }

                partitionPlan = planResult.Value;
                foreach (var w in partitionPlan.Warnings)
                {
                    if (!warnings.Contains(w))
                        warnings.Add(w);
                    logger.Warn("plan", w);
                }

                PrintResolvedPlan(partitionPlan, diskPlan, config, loadedConfig, warnings, logger);
                var shown = config with
                {
                    Oem = config.Oem with { Enabled = config.Oem.Enabled && hasOem },
                    Drivers = hasDrivers ? config.Drivers : config.Drivers with { RelativePath = string.Empty },
                };
                _observer?.PlanReady?.Invoke(new WinPeReadyPlan(shown, diskPlan, partitionPlan));

                // Modo --dry-run encerra aqui sem alterar nenhum disco, registro ou relógio.
                if (options.DryRun)
                {
                    logger.Info("dryrun.done", "Validação (--dry-run) concluída com sucesso. Nenhuma alteração foi realizada.");
                    logger.Flush();
                    return new WinPeAgentRunResult(
                        Succeeded: true,
                        DryRun: true,
                        ExitCode: 0,
                        Message: "Validação (--dry-run) concluída com sucesso.",
                        LoadedConfig: loadedConfig,
                        DiskPlan: diskPlan,
                        PartitionPlan: partitionPlan,
                        FfuResult: ffuResult,
                        Warnings: warnings,
                        LogFilePath: logger.TextLogPath);
                }

                if (!interactive)
                    break;

                var confirm = await _interactive!.ConfirmEraseAsync(partitionPlan, cancellationToken).ConfigureAwait(false);
                if (!confirm.IsSuccess)
                    return await FailAsync("interactive.confirm", confirm.Message ?? "Instalação cancelada pelo usuário.", exitCode: 130).ConfigureAwait(false);

                if (confirm.Value == WinPeConfirmChoice.Erase)
                    break;
            }

            if (interactive && await BackupAsync(snapshot, ffuDestRoot).ConfigureAwait(false) is { } failure)
                return failure;

            // 9 & 10. Contagem regressiva cancelável + Executar plano (particionamento, download, DISM Apply-Image e finalização).
            MarkStage("execute");
            var executor = new WinPePartitionExecutor(
                processRunner: _processRunner,
                diskProbe: _diskProbe,
                fileSystem: _partitionFileSystem,
                countdownGuard: _countdownGuard,
                imageApplier: _imageApplier,
                downloader: _downloaderFactory(config),
                gptLayoutEditor: _gptLayoutEditor,
                timeProvider: _timeProvider,
                onLog: entry => logger.Info($"partition.{entry.StepKind?.ToString() ?? "summary"}", entry.Message, printToConsole: false),
                diskpartPath: Path.Combine(options.SystemDirectory ?? _environment.SystemDirectory, "diskpart.exe"),
                scriptTempDirectory: Path.Combine(logDir, "temp"));

            var execProgress = new Progress<OperationProgress>(p =>
            {
                _observer?.Progress?.Invoke(p);
                if (!string.IsNullOrWhiteSpace(p.Message))
                    logger.Info(p.Stage, p.Message);
            });

            executionStarted = true;
            var execCall = await executor.ExecuteAsync(partitionPlan, config, execProgress, cancellationToken).ConfigureAwait(false);
            partitionExecResult = execCall.Value;
            // Com o layout novo criado, W: é o volume deste plano: em caso de falha os logs podem ir para lá.
            windowsVolumeReady = partitionExecResult?.FinalOsDiskState
                is WinPeDiskExecutionState.OsLayoutCreated or WinPeDiskExecutionState.ImageApplied;
            if (!execCall.IsSuccess)
            {
                var exitCode = execCall.Status == OperationStatus.Cancelled ? 130 : 12;
                failureReason = partitionExecResult?.FailureReason is { } reason ? logger.Sanitize(reason) : null;
                return await FailAsync(
                    "execute",
                    execCall.Message ?? "Falha durante a execução do plano de particionamento/aplicação.",
                    exitCode: exitCode).ConfigureAwait(false);
            }

            windowsVolumeReady = true;
            var finalizeWarning = partitionExecResult?.FinalizeWarning;
            if (finalizeWarning is not null)
            {
                warnings.Add(finalizeWarning);
                logger.Warn("execute", finalizeWarning);
            }

            // 11. Pós-aplicação (bcdboot UEFI, WinRE sem reagentc, unattend.xml, drivers offline, $OEM$, carimbo).
            MarkStage("post-apply");
            var postProbe = await _diskProbe.ProbeAsync(cancellationToken).ConfigureAwait(false);
            var postSnapshot = postProbe.IsSuccess && postProbe.Value is not null ? postProbe.Value : snapshot;

            var postReq = new WinPePostApplyRequest(
                Config: config,
                DiskPlan: diskPlan,
                PostPartitionSnapshot: postSnapshot,
                MediaRoot: loadedConfig.MediaRoot,
                AnswerFilePath: loadedConfig.AnswerFilePath,
                SystemVolumeLetter: WinPeDiskpartScriptBuilder.DefaultSystemLetter,
                WindowsVolumeLetter: WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
                // Sem a finalização completa não há Recovery confiável: o winre.wim fica em Windows\System32\Recovery.
                RecoveryVolumeLetter: config.Disk.Recovery == WinPeRecoveryMode.Partition && finalizeWarning is null
                    ? WinPeDiskpartScriptBuilder.DefaultRecoveryLetter
                    : null);

            var postCall = await _postApplyService.ApplyAsync(postReq, execProgress, cancellationToken).ConfigureAwait(false);
            if (!postCall.IsSuccess || postCall.Value is null)
            {
                return await FailAsync(
                    "post-apply",
                    postCall.Message ?? "Falha durante a etapa de pós-aplicação.",
                    exitCode: 13).ConfigureAwait(false);
            }

            postApplyResult = postCall.Value;
            foreach (var w in postApplyResult.Warnings)
            {
                warnings.Add(w);
                logger.Warn("post-apply", w);
            }

            // 12. Copiar logs para o Windows aplicado e para a mídia (se configurado).
            logger.Info("agent.done", "Instalação concluída com sucesso. Copiando logs para o Windows aplicado...");
            var copiedWindowsLog = await logger.CopyLogsToWindowsAsync(
                WinPeDiskpartScriptBuilder.DefaultWindowsLetter,
                _environment.DismLogPath,
                cancellationToken).ConfigureAwait(false);

            if (config.Behavior.LogToMedia)
                await logger.CopyLogsToMediaAsync(loadedConfig.MediaRoot, _environment.DismLogPath, cancellationToken).ConfigureAwait(false);

            // 13. Reiniciar / desligar / permanecer conforme a configuração.
            MarkStage("power-action");
            var powerCall = await _powerActionService.ExecuteAsync(
                config.Behavior.PostInstallAction,
                config.Behavior.RebootCountdownSeconds,
                config.Behavior.PauseBeforeReboot,
                cancellationToken).ConfigureAwait(false);

            if (!powerCall.IsSuccess && powerCall.Status != OperationStatus.Cancelled)
            {
                warnings.Add($"Aviso ao executar ação final ({config.Behavior.PostInstallAction}): {powerCall.Message}");
                logger.Warn("power-action", powerCall.Message ?? "Falha na ação final de energia.");
            }

            return new WinPeAgentRunResult(
                Succeeded: true,
                DryRun: false,
                ExitCode: 0,
                Message: "Instalação concluída com sucesso.",
                LoadedConfig: loadedConfig,
                DiskPlan: diskPlan,
                PartitionPlan: partitionPlan,
                FfuResult: ffuResult,
                PartitionExecution: partitionExecResult,
                PostApply: postApplyResult,
                ExecutedPowerAction: config.Behavior.PostInstallAction,
                Warnings: warnings,
                LogFilePath: logger.TextLogPath,
                CopiedWindowsLogPath: copiedWindowsLog);
        }
        catch (OperationCanceledException)
        {
            return await FailAsync("agent.cancel", "Operação cancelada pelo usuário.", exitCode: 130).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return await FailAsync("agent.exception", $"Erro inesperado: {ex.Message}", exitCode: 1).ConfigureAwait(false);
        }
    }

    /// <summary>Quais discos a escolha manual aceitaria, com o motivo dos recusados.</summary>
    private List<WinPeDiskOption> DescribeDisks(
        WinPeDiskProbeSnapshot snapshot,
        WinPeAutonomousConfig config,
        WinPeDiskSelectionContext context) =>
        snapshot.Disks
            .OrderBy(d => d.DiskNumber)
            .Select(d =>
            {
                var result = WinPeDiskSelector.Select(
                    snapshot,
                    config.Disk with { WipeScope = WinPeWipeScope.OsDiskOnly },
                    context with { ChosenOsDiskNumber = d.DiskNumber });
                var repeat = WinPeRepeatInstallGuard.CheckDisk(
                    d,
                    config.MediaId,
                    config.Safety.BlockRepeatInstall,
                    path => _partitionFileSystem.ReadAllText(path));
                return new WinPeDiskOption(
                    d,
                    result.IsSuccess,
                    result.IsSuccess ? null : result.Message,
                    repeat.Value is { IsBlocked: true } ? repeat.Value.Reason : null);
            })
            .ToList();

    private OperationResult CheckRepeatInstallOnVolumes(
        IReadOnlyList<string> mountedRoots,
        string mediaRoot,
        WinPeAutonomousConfig config)
    {
        if (!config.Safety.BlockRepeatInstall)
            return OperationResult.Ok();

        var normalizedMedia = WinPeDiskSelector.NormalizeVolumeRoot(mediaRoot);
        foreach (var rawRoot in mountedRoots)
        {
            var root = WinPeDiskSelector.NormalizeVolumeRoot(rawRoot);
            if (root is null
                || root.Equals("X:\\", StringComparison.OrdinalIgnoreCase)
                || string.Equals(root, normalizedMedia, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stampPath = Path.Combine(root, WinPeMediaStamp.DefaultRelativePath);
            var content = _partitionFileSystem.ReadAllText(stampPath);
            if (content is null)
                continue;

            var parsed = WinPeConfigSerializer.DeserializeMediaStamp(content);
            if (!parsed.IsSuccess || parsed.Value is null)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"Marcador de instalação corrompido em '{stampPath}'.");
            }

            if (parsed.Value.MediaId == config.MediaId)
            {
                return OperationResult.Fail(
                    OperationErrorCode.InvalidArgument,
                    $"O volume '{root}' já foi instalado por esta mídia em {WinPeRepeatInstallGuard.FormatInstalledAt(parsed.Value.InstalledAtUtc)}.");
            }
        }

        return OperationResult.Ok();
    }

    private async Task PrepareWinPeSessionAsync(
        WinPeAutonomousConfig config,
        string mediaRoot,
        WinPeAgentLogger logger,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        var wpeutil = Path.Combine(_environment.SystemDirectory, "wpeutil.exe");
        if (!string.IsNullOrWhiteSpace(config.Locale.Keyboard))
        {
            var kb = await _processRunner.RunAsync(
                new ProcessRunOptions(wpeutil, ["SetKeyboardLayout", config.Locale.Keyboard], Timeout: PeSetupToolTimeout, CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);
            if (kb.TimedOut || kb.ExitCode != 0)
                warnings.Add($"Aviso: não foi possível definir o layout de teclado '{config.Locale.Keyboard}'.");
        }

        if (config.Behavior.HighPerformancePowerPlan && _environment.IsOnBattery != true)
        {
            var powercfg = Path.Combine(_environment.SystemDirectory, "powercfg.exe");
            await _processRunner.RunAsync(
                new ProcessRunOptions(powercfg, ["/s", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"], Timeout: PeSetupToolTimeout, CloseStandardInput: true),
                cancellationToken).ConfigureAwait(false);
        }

        // Carrega drivers extras do $WinPEDriver$ via drvload.exe se a pasta existir na mídia.
        if (!string.IsNullOrWhiteSpace(config.Drivers.RelativePath))
        {
            var driversDir = Path.Combine(mediaRoot, config.Drivers.RelativePath.Replace('/', '\\'));
            if (_partitionFileSystem.DirectoryExists(driversDir) && Directory.Exists(driversDir))
            {
                var drvload = Path.Combine(_environment.SystemDirectory, "drvload.exe");
                var failed = false;
                _observer?.Startup?.Invoke(new WinPeStartupStatus(WinPeStartupPart.Drivers, WinPeStartupState.Running));
                foreach (var inf in Directory.EnumerateFiles(driversDir, "*.inf", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    logger.Info("drivers.pe", $"Carregando driver '{Path.GetFileName(inf)}' no WinPE...", printToConsole: false);
                    var run = await _processRunner.RunAsync(
                        new ProcessRunOptions(drvload, [inf], Timeout: PeSetupToolTimeout, CloseStandardInput: true),
                        cancellationToken).ConfigureAwait(false);
                    if (run.TimedOut || run.ExitCode != 0)
                    {
                        failed = true;
                        var warning = $"Aviso: drvload falhou para '{Path.GetFileName(inf)}' (código {run.ExitCode}).";
                        warnings.Add(warning);
                        logger.Warn("drivers.pe", warning);
                    }
                }

                _observer?.Startup?.Invoke(new WinPeStartupStatus(
                    WinPeStartupPart.Drivers, failed ? WinPeStartupState.Failed : WinPeStartupState.Ready));
            }
        }
    }

    private static string? ResolveExternalFfuRoot(
        WinPeAutonomousConfig config,
        string mediaRoot,
        WinPeDiskProbeSnapshot snapshot)
    {
        if (!config.Ffu.Enabled || config.Ffu.Destination.Mode != WinPeFfuDestinationMode.ExternalDrive)
            return null;

        // Preferência: volume da própria mídia se for de disco externo/gravável; senão primeiro volume de disco USB/removível.
        var normalizedMedia = WinPeDiskSelector.NormalizeVolumeRoot(mediaRoot);
        if (normalizedMedia is not null)
        {
            var mediaVol = snapshot.Volumes.FirstOrDefault(v =>
                string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(v.RootPath), normalizedMedia, StringComparison.OrdinalIgnoreCase));
            if (mediaVol is not null && mediaVol.DiskNumbers.Count > 0)
                return normalizedMedia;
        }

        var externalDisk = snapshot.Disks.FirstOrDefault(d => d.IsRemovableOrExternalBus && d.VolumeRoots.Count > 0);
        return externalDisk is not null ? WinPeDiskSelector.NormalizeVolumeRoot(externalDisk.VolumeRoots[0]) : null;
    }

    private void PrintResolvedPlan(
        WinPePartitionPlan plan,
        WinPeDiskSelectionPlan diskPlan,
        WinPeAutonomousConfig config,
        WinPeLoadedMediaConfig loaded,
        IReadOnlyList<string> warnings,
        WinPeAgentLogger logger)
    {
        logger.Info("plan.summary", "---------------- PLANO RESOLVIDO ----------------");
        logger.Info("plan.summary", $"Mídia: {loaded.MediaRoot} | MediaId: {config.MediaId}");
        logger.Info("plan.summary", $"Estratégia: {plan.Strategy} | Layout: {plan.ResolvedLayout}");
        logger.Info("plan.summary", $"Disco do SO: Disco {plan.OsDisk.DiskNumber} ({plan.OsDisk.Model}, {FormatGiB(plan.OsDisk.SizeBytes)})");
        logger.Info("plan.summary", $"Discos secundários a formatar: {plan.SecondaryDisks.Count}");
        logger.Info("plan.summary", $"Discos protegidos: {diskPlan.ProtectedDisks.Count}");
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            logger.Info("plan.step", $"  {i + 1}. [{step.Kind}] {step.Description}");
        }

        if (warnings.Count > 0)
            logger.Info("plan.summary", $"Avisos acumulados: {warnings.Count}");
        logger.Info("plan.summary", "-------------------------------------------------");
    }

    private static string FormatGiB(long bytes) =>
        $"{(bytes / (double)WinPeDiskSelector.BytesPerGiB).ToString("0.00", CultureInfo.InvariantCulture)} GiB";
}
