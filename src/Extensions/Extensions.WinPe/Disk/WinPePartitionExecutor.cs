using System.Text;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Agent;

namespace WinProvision.Extensions.WinPe.Disk;

/// <summary>
/// Executa um <see cref="WinPePartitionPlan"/> produzido pelo planejador puro exclusivamente via interfaces
/// (<see cref="IProcessRunner"/>, <see cref="IWinPeDiskProbe"/>, <see cref="IWinPeGptLayoutEditor"/>,
/// <see cref="IWinPePartitionFileSystem"/>, <see cref="IWinPeCountdownGuard"/>, <see cref="IWinPeImageApplier"/>
/// e <see cref="IWindowsImageDownloader"/>).
/// </summary>
public sealed class WinPePartitionExecutor
{
    private const int MaxWipeAttempts = 3;
    private static readonly TimeSpan DiskpartTimeout = TimeSpan.FromMinutes(10);

    private readonly IProcessRunner _processRunner;
    private readonly IWinPeDiskProbe _diskProbe;
    private readonly IWinPeGptLayoutEditor _gptLayoutEditor;
    private readonly IWinPePartitionFileSystem _fileSystem;
    private readonly IWinPeCountdownGuard _countdownGuard;
    private readonly IWinPeImageApplier _imageApplier;
    private readonly IWindowsImageDownloader? _downloader;
    private readonly TimeProvider _timeProvider;
    private readonly Action<WinPePartitionLogEntry>? _onLog;
    private readonly string _diskpartPath;
    private readonly string _scriptTempDirectory;
    private readonly TimeSpan _settleDelay;
    private Action<int, string>? _warn;

    public WinPePartitionExecutor(
        IProcessRunner processRunner,
        IWinPeDiskProbe diskProbe,
        IWinPePartitionFileSystem fileSystem,
        IWinPeCountdownGuard countdownGuard,
        IWinPeImageApplier imageApplier,
        IWindowsImageDownloader? downloader = null,
        IWinPeGptLayoutEditor? gptLayoutEditor = null,
        TimeProvider? timeProvider = null,
        Action<WinPePartitionLogEntry>? onLog = null,
        string? diskpartPath = null,
        string? scriptTempDirectory = null,
        TimeSpan? settleDelay = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _diskProbe = diskProbe ?? throw new ArgumentNullException(nameof(diskProbe));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _countdownGuard = countdownGuard ?? throw new ArgumentNullException(nameof(countdownGuard));
        _imageApplier = imageApplier ?? throw new ArgumentNullException(nameof(imageApplier));
        _downloader = downloader;
        _gptLayoutEditor = gptLayoutEditor ?? new Win32WinPeGptLayoutEditor(_diskProbe);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onLog = onLog;
        _diskpartPath = string.IsNullOrWhiteSpace(diskpartPath)
            ? Path.Combine(Environment.SystemDirectory, "diskpart.exe")
            : diskpartPath;
        _scriptTempDirectory = string.IsNullOrWhiteSpace(scriptTempDirectory)
            ? Path.GetTempPath()
            : scriptTempDirectory;
        _settleDelay = settleDelay ?? WinPeDiskSettle.DefaultDelay;
    }

    public async Task<OperationResult<WinPePartitionExecutionResult>> ExecuteAsync(
        WinPePartitionPlan plan,
        WinPeAutonomousConfig config,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(config);

        var logs = new List<WinPePartitionLogEntry>();
        var diskStates = new Dictionary<int, WinPeDiskExecutionState>
        {
            [plan.OsDisk.DiskNumber] = WinPeDiskExecutionState.Intact,
        };
        foreach (var sec in plan.SecondaryDisks)
            diskStates[sec.DiskNumber] = WinPeDiskExecutionState.Intact;

        var stagePresent = plan.Strategy == WinPePartitionStrategyResolved.StageOnTargetDiskResume;
        var stageRemoved = false;
        string? finalizeWarning = null;
        var countdownCompleted = false;
        var imageAppliedSucceeded = false;
        var revalidatedDisks = new HashSet<int>();
        var resolvedStagePartitionId = plan.StagePartitionId;
        WinPeDiskProbeSnapshot? lastRevalidatedSnapshot = null;
        WinPePartitionStepKind? lastCompleted = null;

        void Log(string level, WinPePartitionStepKind? kind, int? diskNumber, string message)
        {
            var state = diskNumber.HasValue && diskStates.TryGetValue(diskNumber.Value, out var s)
                ? s
                : diskStates[plan.OsDisk.DiskNumber];
            var entry = new WinPePartitionLogEntry(
                _timeProvider.GetUtcNow(),
                level,
                kind,
                diskNumber,
                state,
                message);
            logs.Add(entry);
            _onLog?.Invoke(entry);
        }

        _warn = (diskNumber, message) => Log("WARN", null, diskNumber, message);

        OperationResult<WinPePartitionExecutionResult> BuildFailure(
            OperationStatus status,
            OperationErrorCode code,
            WinPePartitionStepKind? failedStep,
            string reason,
            int? exitCode = null)
        {
            var stagePreserved = stagePresent && !stageRemoved;
            var summary = BuildStateSummary(plan, diskStates, stagePreserved, failedStep, reason);
            Log(status == OperationStatus.Cancelled ? "WARN" : "ERROR", failedStep, plan.OsDisk.DiskNumber, summary);

            var executionResult = new WinPePartitionExecutionResult(
                Succeeded: false,
                Strategy: plan.Strategy,
                FinalOsDiskState: diskStates[plan.OsDisk.DiskNumber],
                DiskStates: new Dictionary<int, WinPeDiskExecutionState>(diskStates),
                LastCompletedStep: lastCompleted,
                FailedStep: failedStep,
                StagePreserved: stagePreserved,
                StateSummary: summary,
                Logs: logs,
                FailureReason: reason);

            return new OperationResult<WinPePartitionExecutionResult>(status, executionResult, code, summary, exitCode);
        }

        if (plan.ResolvedLayout != WinPePartitionLayout.Gpt)
        {
            return BuildFailure(
                OperationStatus.Failed,
                OperationErrorCode.InvalidArgument,
                null,
                "Execução abortada: apenas layout GPT/UEFI é suportado nesta etapa.");
        }

        if (plan.Steps.Count == 0)
        {
            return BuildFailure(
                OperationStatus.Failed,
                OperationErrorCode.InvalidArgument,
                null,
                "Execução abortada: o plano de particionamento não possui passos.");
        }

        Log("INFO", null, plan.OsDisk.DiskNumber, $"Iniciando plano '{plan.Strategy}' ({plan.Steps.Count} passos).");

        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];

            // Cancelamento só ocorre entre passos (nunca no meio de diskpart ou escrita de layout GPT).
            if (cancellationToken.IsCancellationRequested)
            {
                return BuildFailure(
                    OperationStatus.Cancelled,
                    OperationErrorCode.Cancelled,
                    step.Kind,
                    $"Execução cancelada antes do passo '{step.Kind}'.");
            }

            if (step.IsDestructive && !countdownCompleted)
            {
                return BuildFailure(
                    OperationStatus.Failed,
                    OperationErrorCode.InvalidArgument,
                    step.Kind,
                    $"Segurança: tentativa de executar passo destrutivo '{step.Kind}' sem contagem regressiva concluída.");
            }

            if (RequiresFreshRevalidation(step.Kind))
            {
                if (!step.DiskNumber.HasValue || !revalidatedDisks.Remove(step.DiskNumber.Value))
                {
                    return BuildFailure(
                        OperationStatus.Failed,
                        OperationErrorCode.InvalidArgument,
                        step.Kind,
                        $"Segurança: o disco {step.DiskNumber} não foi revalidado imediatamente antes de '{step.Kind}'.");
                }
            }

            if (step.Kind == WinPePartitionStepKind.FinalizeRemoveStageAndExtend && !imageAppliedSucceeded)
            {
                return BuildFailure(
                    OperationStatus.Failed,
                    OperationErrorCode.InvalidArgument,
                    step.Kind,
                    "Segurança: WP_STAGE não pode ser removida antes de a aplicação da imagem ser concluída com sucesso.");
            }

            var percent = (int)((i * 100.0) / plan.Steps.Count);
            progress?.Report(new OperationProgress($"partition.{step.Kind}", percent, step.Description));
            Log("INFO", step.Kind, step.DiskNumber, step.Description);

            try
            {
                OperationResult stepResult;
                switch (step.Kind)
                {
                    case WinPePartitionStepKind.VerifyLocalImage:
                        stepResult = ExecuteVerifyLocalImage(step);
                        break;

                    case WinPePartitionStepKind.DownloadImage:
                        stepResult = await ExecuteDownloadAsync(step, diskStates, progress, cancellationToken).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.Countdown:
                        stepResult = await ExecuteCountdownAsync(step, plan, cancellationToken).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.RevalidateTarget:
                    {
                        var reval = await ExecuteRevalidateAsync(step, revalidatedDisks, cancellationToken).ConfigureAwait(false);
                        stepResult = reval;
                        if (reval.IsSuccess)
                            lastRevalidatedSnapshot = reval.Value;
                        break;
                    }

                    case WinPePartitionStepKind.ShrinkAndCreateStagePartition:
                    {
                        var shrink = await ExecuteShrinkAndCreateStageAsync(
                            step,
                            lastRevalidatedSnapshot,
                            diskStates).ConfigureAwait(false);
                        stepResult = shrink;
                        if (shrink.IsSuccess)
                            resolvedStagePartitionId = shrink.Value;
                        break;
                    }

                    case WinPePartitionStepKind.StageImageToPartition:
                        stepResult = await ExecuteStageImageToPartitionAsync(
                            step,
                            plan,
                            config,
                            resolvedStagePartitionId,
                            diskStates,
                            cancellationToken).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout:
                        stepResult = await ExecuteSelectiveDeleteAndCreateOsLayoutAsync(
                            step,
                            resolvedStagePartitionId,
                            diskStates).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.CleanAndCreateOsLayout:
                        stepResult = await ExecuteCleanAndCreateOsLayoutAsync(step, plan, diskStates).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.CleanAndCreateSecondaryDataDisk:
                        stepResult = await ExecuteCleanSecondaryDiskAsync(step, plan, diskStates).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.ApplyImage:
                        stepResult = await ExecuteApplyImageAsync(step, config, diskStates, progress, cancellationToken).ConfigureAwait(false);
                        break;

                    case WinPePartitionStepKind.FinalizeRemoveStageAndExtend:
                    {
                        var finalize = await ExecuteFinalizeRemoveStageAsync(step, resolvedStagePartitionId, diskStates).ConfigureAwait(false);
                        stepResult = finalize;
                        if (finalize.IsSuccess)
                        {
                            stageRemoved = finalize.Value!.StageRemoved;
                            finalizeWarning = finalize.Value.Warning;
                            if (finalizeWarning is not null)
                                Log("WARN", step.Kind, step.DiskNumber, finalizeWarning);
                        }

                        break;
                    }

                    case WinPePartitionStepKind.CleanupStageFolder:
                        stepResult = ExecuteCleanupStageFolder(step, diskStates);
                        break;

                    default:
                        stepResult = OperationResult.Fail(OperationErrorCode.InvalidArgument, $"Passo desconhecido: '{step.Kind}'.");
                        break;
                }

                if (!stepResult.IsSuccess)
                {
                    var failStatus = stepResult.ErrorCode == OperationErrorCode.Cancelled || cancellationToken.IsCancellationRequested
                        ? OperationStatus.Cancelled
                        : OperationStatus.Failed;
                    return BuildFailure(
                        failStatus,
                        stepResult.ErrorCode,
                        step.Kind,
                        stepResult.Message ?? $"Falha no passo '{step.Kind}'.",
                        stepResult.NativeExitCode);
                }

                if (step.Kind == WinPePartitionStepKind.Countdown)
                    countdownCompleted = true;
                else if (step.Kind == WinPePartitionStepKind.ShrinkAndCreateStagePartition)
                    stagePresent = true;
                else if (step.Kind == WinPePartitionStepKind.ApplyImage)
                    imageAppliedSucceeded = true;

                lastCompleted = step.Kind;
                Log("INFO", step.Kind, step.DiskNumber, $"Passo '{step.Kind}' concluído com sucesso.");
            }
            catch (OperationCanceledException)
            {
                return BuildFailure(
                    OperationStatus.Cancelled,
                    OperationErrorCode.Cancelled,
                    step.Kind,
                    $"Execução cancelada durante o passo '{step.Kind}'.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return BuildFailure(
                    OperationStatus.Failed,
                    OperationErrorCode.Unknown,
                    step.Kind,
                    $"Erro inesperado durante '{step.Kind}': {ex.Message}");
            }
        }

        diskStates[plan.OsDisk.DiskNumber] = WinPeDiskExecutionState.Finalized;
        var finalSummary = BuildStateSummary(plan, diskStates, stagePreserved: stagePresent && !stageRemoved, failedStep: null, reason: "Concluído com sucesso.");
        Log("INFO", null, plan.OsDisk.DiskNumber, finalSummary);
        progress?.Report(new OperationProgress("partition.done", 100, "Particionamento e aplicação concluídos."));

        return OperationResults.Ok(new WinPePartitionExecutionResult(
            Succeeded: true,
            Strategy: plan.Strategy,
            FinalOsDiskState: diskStates[plan.OsDisk.DiskNumber],
            DiskStates: new Dictionary<int, WinPeDiskExecutionState>(diskStates),
            LastCompletedStep: lastCompleted,
            FailedStep: null,
            StagePreserved: stagePresent && !stageRemoved,
            StateSummary: finalSummary,
            Logs: logs,
            FinalizeWarning: finalizeWarning));
    }

    private static bool RequiresFreshRevalidation(WinPePartitionStepKind kind) =>
        kind is WinPePartitionStepKind.ShrinkAndCreateStagePartition
            or WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout
            or WinPePartitionStepKind.CleanAndCreateOsLayout
            or WinPePartitionStepKind.CleanAndCreateSecondaryDataDisk;

    private OperationResult ExecuteVerifyLocalImage(WinPePartitionStep step)
    {
        if (string.IsNullOrWhiteSpace(step.ImagePath) || !step.ExpectedSizeBytes.HasValue || step.ExpectedSizeBytes.Value <= 0)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Passo VerifyLocalImage sem caminho ou tamanho esperado.");

        if (step.SplitPartPaths is { Count: > 0 })
        {
            long totalSize = 0;
            foreach (var part in step.SplitPartPaths)
            {
                if (!_fileSystem.FileExists(part))
                {
                    return OperationResult.Fail(
                        OperationErrorCode.PackageNotFound,
                        $"Parte da imagem local .swm não encontrada antes da contagem regressiva: '{part}'.");
                }

                var len = _fileSystem.GetFileLength(part);
                if (len <= 0)
                {
                    return OperationResult.Fail(
                        OperationErrorCode.InvalidArgument,
                        $"Parte da imagem local .swm está vazia: '{part}'.");
                }

                totalSize += len;
            }

            if (totalSize != step.ExpectedSizeBytes.Value)
            {
                return OperationResult.Fail(
                    OperationErrorCode.HashMismatch,
                    $"Tamanho total da sequência .swm divergiu antes da contagem regressiva (esperado {step.ExpectedSizeBytes.Value}, obtido {totalSize}).");
            }

            return OperationResult.Ok();
        }

        if (!_fileSystem.FileExists(step.ImagePath))
        {
            return OperationResult.Fail(
                OperationErrorCode.PackageNotFound,
                $"Imagem local não encontrada antes da contagem regressiva: '{step.ImagePath}'.");
        }

        var actualLength = _fileSystem.GetFileLength(step.ImagePath);
        if (actualLength != step.ExpectedSizeBytes.Value)
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                $"Tamanho da imagem local '{step.ImagePath}' divergiu antes da contagem regressiva (esperado {step.ExpectedSizeBytes.Value}, obtido {actualLength}).");
        }

        return OperationResult.Ok();
    }

    private async Task<OperationResult> ExecuteDownloadAsync(
        WinPePartitionStep step,
        Dictionary<int, WinPeDiskExecutionState> diskStates,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (_downloader is null)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Downloader de imagem não foi configurado no executor.");

        if (step.DownloadImage is null || string.IsNullOrWhiteSpace(step.DestinationDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Passo de download sem imagem ou diretório de destino.");

        if (step.DiskNumber.HasValue && diskStates[step.DiskNumber.Value] == WinPeDiskExecutionState.Intact)
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.DownloadingToExistingVolume;

        var download = await _downloader.DownloadAsync(
            step.DownloadImage,
            step.DestinationDirectory,
            progress,
            cancellationToken).ConfigureAwait(false);

        if (!download.IsSuccess || string.IsNullOrWhiteSpace(download.Value))
        {
            if (step.DiskNumber.HasValue && diskStates[step.DiskNumber.Value] == WinPeDiskExecutionState.DownloadingToExistingVolume)
                diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Intact;

            return OperationResult.Fail(
                download.ErrorCode,
                download.Message ?? "Falha ao baixar a imagem do Windows.",
                download.NativeExitCode);
        }

        if (step.DiskNumber.HasValue && diskStates[step.DiskNumber.Value] == WinPeDiskExecutionState.DownloadingToExistingVolume)
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Intact;

        return OperationResult.Ok($"Imagem baixada e verificada em '{download.Value}'.");
    }

    private async Task<OperationResult> ExecuteCountdownAsync(
        WinPePartitionStep step,
        WinPePartitionPlan plan,
        CancellationToken cancellationToken)
    {
        var seconds = step.CountdownSeconds ?? 0;
        return await _countdownGuard.WaitAsync(seconds, plan, cancellationToken).ConfigureAwait(false);
    }

    private async Task<OperationResult<WinPeDiskProbeSnapshot>> ExecuteRevalidateAsync(
        WinPePartitionStep step,
        HashSet<int> revalidatedDisks,
        CancellationToken cancellationToken)
    {
        if (step.ExpectedTarget is null || !step.DiskNumber.HasValue)
            return OperationResults.Fail<WinPeDiskProbeSnapshot>(OperationErrorCode.InvalidArgument, "Passo de revalidação sem identidade do disco alvo.");

        var probe = await _diskProbe.ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!probe.IsSuccess || probe.Value is null)
            return OperationResults.Fail<WinPeDiskProbeSnapshot>(probe.ErrorCode, probe.Message ?? "Falha ao sondar discos para revalidação.");

        var check = WinPeDiskSelector.RevalidateTargets([step.ExpectedTarget], probe.Value);
        if (!check.IsSuccess)
            return OperationResults.Fail<WinPeDiskProbeSnapshot>(check.ErrorCode, check.Message!);

        revalidatedDisks.Add(step.DiskNumber.Value);
        return OperationResults.Ok(probe.Value);
    }

    private async Task<OperationResult<Guid>> ExecuteShrinkAndCreateStageAsync(
        WinPePartitionStep step,
        WinPeDiskProbeSnapshot? preSnapshot,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (!step.DiskNumber.HasValue
            || !step.TargetPartitionId.HasValue
            || step.TargetPartitionId.Value == Guid.Empty
            || !step.SourceVolumeLetter.HasValue
            || !step.SizeMb.HasValue
            || !step.StageVolumeLetter.HasValue)
        {
            return OperationResults.Fail<Guid>(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para ShrinkAndCreateStagePartition.");
        }

        // Conferir antes do SHRINK que a letra do volume corresponde exatamente ao PartitionId GPT planejado.
        if (preSnapshot is null)
        {
            var probe = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
            if (!probe.IsSuccess || probe.Value is null)
                return OperationResults.Fail<Guid>(probe.ErrorCode, probe.Message ?? "Falha ao sondar disco antes do SHRINK.");
            preSnapshot = probe.Value;
        }

        var sourceRoot = $"{char.ToUpperInvariant(step.SourceVolumeLetter.Value)}:\\";
        var preDisk = preSnapshot.Disks.FirstOrDefault(d => d.DiskNumber == step.DiskNumber.Value);
        var matchingPart = preDisk?.Partitions?.FirstOrDefault(p => p.PartitionId == step.TargetPartitionId.Value);
        if (matchingPart is null
            || !string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(matchingPart.VolumeRoot), sourceRoot, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResults.Fail<Guid>(
                OperationErrorCode.InvalidArgument,
                $"Segurança: o volume '{sourceRoot}' no disco {step.DiskNumber.Value} não corresponde ao PartitionId GPT planejado ({step.TargetPartitionId.Value}).");
        }

        var script = WinPeDiskpartScriptBuilder.BuildShrinkAndCreateStageScript(
            step.DiskNumber.Value,
            step.SourceVolumeLetter.Value,
            step.SizeMb.Value,
            step.StageVolumeLetter.Value);
        if (!script.IsSuccess || script.Value is null)
            return OperationResults.Fail<Guid>(script.ErrorCode, script.Message!);

        var runResult = await RunDiskpartAndVerifySnapshotAsync(
            script.Value,
            step.DiskNumber.Value,
            expectedMinPartitions: step.ExpectedMinimumPartitionsAfter,
            requiredVolumesOnDisk: step.ExpectedVolumeRootAfter is null ? [] : [step.ExpectedVolumeRootAfter]).ConfigureAwait(false);

        if (!runResult.IsSuccess || runResult.Value is null)
            return OperationResults.Fail<Guid>(runResult.ErrorCode, runResult.Message!, runResult.NativeExitCode);

        // Identificar o PartitionId GPT da partição WP_STAGE recém-criada pelo volume T:\.
        var stageRoot = $"{char.ToUpperInvariant(step.StageVolumeLetter.Value)}:\\";
        var postDisk = runResult.Value.Disks.First(d => d.DiskNumber == step.DiskNumber.Value);
        var stageEntry = postDisk.Partitions?.FirstOrDefault(p =>
            p.PartitionId != Guid.Empty
            && string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot), stageRoot, StringComparison.OrdinalIgnoreCase));

        if (stageEntry is null)
        {
            return OperationResults.Fail<Guid>(
                OperationErrorCode.Unknown,
                $"WP_STAGE criada em '{stageRoot}', mas seu PartitionId GPT não foi confirmado na releitura do layout.");
        }

        diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.StagePartitionCreated;
        return OperationResults.Ok(stageEntry.PartitionId);
    }

    private async Task<OperationResult> ExecuteStageImageToPartitionAsync(
        WinPePartitionStep step,
        WinPePartitionPlan plan,
        WinPeAutonomousConfig config,
        Guid? stagePartitionId,
        Dictionary<int, WinPeDiskExecutionState> diskStates,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(step.SourcePath)
            || string.IsNullOrWhiteSpace(step.DestinationDirectory)
            || string.IsNullOrWhiteSpace(step.ImagePath)
            || step.DownloadImage is null
            || string.IsNullOrWhiteSpace(step.ExpectedHash)
            || !step.ExpectedSizeBytes.HasValue)
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para copiar a imagem para WP_STAGE.");
        }

        if (!_fileSystem.FileExists(step.SourcePath))
        {
            return OperationResult.Fail(
                OperationErrorCode.PackageNotFound,
                $"Arquivo baixado não encontrado em '{step.SourcePath}' para cópia para WP_STAGE.");
        }

        _fileSystem.CreateDirectory(step.DestinationDirectory);
        await _fileSystem.CopyFileAsync(step.SourcePath, step.ImagePath, cancellationToken).ConfigureAwait(false);

        if (!_fileSystem.FileExists(step.ImagePath) || _fileSystem.GetFileLength(step.ImagePath) != step.ExpectedSizeBytes.Value)
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                $"O tamanho da imagem copiada para '{step.ImagePath}' não confere com o catálogo.");
        }

        var useSha256 = step.ExpectedHash.Length == 64;
        var actualHash = await _fileSystem.ComputeHashHexAsync(step.ImagePath, useSha256, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, step.ExpectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(
                OperationErrorCode.HashMismatch,
                $"O hash da imagem copiada para '{step.ImagePath}' não confere (esperado {step.ExpectedHash}, obtido {actualHash}).");
        }

        var state = new WinPeStageState
        {
            SchemaVersion = WinPeStageState.CurrentSchemaVersion,
            MediaId = config.MediaId,
            EsdFileName = step.DownloadImage.FileName,
            Hash = step.ExpectedHash.ToLowerInvariant(),
            SizeBytes = step.ExpectedSizeBytes.Value,
            TargetDiskNumber = plan.OsDisk.DiskNumber,
            TargetDiskSerial = plan.OsDisk.SerialNumber,
            TargetDiskModel = plan.OsDisk.Model,
            StagePartitionId = stagePartitionId,
            CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime.ToString("O"),
        };

        var statePath = Path.Combine(step.DestinationDirectory, WinPeStageState.DefaultStateFileName);
        _fileSystem.WriteAllText(statePath, WinPeConfigSerializer.SerializeStageState(state));

        // Só remove o arquivo temporário da partição antiga depois que a cópia em WP_STAGE foi validada.
        _fileSystem.DeleteFile(step.SourcePath);

        if (step.DiskNumber.HasValue)
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.StageImageVerified;

        return OperationResult.Ok();
    }

    private async Task<OperationResult> ExecuteSelectiveDeleteAndCreateOsLayoutAsync(
        WinPePartitionStep step,
        Guid? resolvedStagePartitionId,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (!step.DiskNumber.HasValue
            || step.PartitionIdsToDelete is null
            || (step.PartitionIdsToDelete.Count == 0 && !step.PreservePartitionId.HasValue)
            || !step.SystemPartitionMb.HasValue
            || !step.SystemVolumeLetter.HasValue
            || !step.WindowsVolumeLetter.HasValue
            || !step.StageVolumeLetter.HasValue)
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para exclusão seletiva por GUID GPT.");
        }

        var preserveId = step.PreservePartitionId ?? resolvedStagePartitionId;
        if (!preserveId.HasValue || preserveId.Value == Guid.Empty)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                "Segurança: PartitionId GPT de WP_STAGE não identificado antes da exclusão seletiva.");
        }

        // 1. Reler o layout imediatamente antes e confirmar que o conjunto atual é EXATAMENTE {GUIDs antigos} + {WP_STAGE}.
        var preProbe = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        if (!preProbe.IsSuccess || preProbe.Value is null)
            return OperationResult.Fail(preProbe.ErrorCode, preProbe.Message ?? "Falha ao reler layout antes da exclusão seletiva.");

        var deleteRequest = new WinPeSelectiveDeleteGptRequest(
            DiskNumber: step.DiskNumber.Value,
            PreservePartitionId: preserveId.Value,
            PreserveVolumeLetter: step.StageVolumeLetter.Value,
            ExpectedOldPartitionIds: step.PartitionIdsToDelete);

        var preCheck = Win32WinPeGptLayoutEditor.ValidateExactPartitionSet(
            preProbe.Value,
            deleteRequest,
            char.ToUpperInvariant(step.StageVolumeLetter.Value),
            out _);
        if (!preCheck.IsSuccess)
            return preCheck;

        // Última conferência com o sistema antigo ainda intacto: o layout novo precisa caber antes de WP_STAGE.
        var stageOffset = preProbe.Value.Disks
            .First(d => d.DiskNumber == step.DiskNumber.Value).Partitions!
            .First(p => p.PartitionId == preserveId.Value).StartingOffsetBytes;
        var requiredBeforeStage = WinPePartitionPlanner.RequiredBytesBeforeStage(step.SystemPartitionMb.Value);
        if (stageOffset < requiredBeforeStage)
        {
            return OperationResult.Fail(
                OperationErrorCode.InvalidArgument,
                $"Abortado antes de apagar: há {stageOffset / WinPePartitionPlanner.BytesPerMiB} MiB antes de WP_STAGE e o layout novo exige {requiredBeforeStage / WinPePartitionPlanner.BytesPerMiB} MiB. " +
                "Use a estratégia de limpar o disco antes de baixar.");
        }

        // 2. Excluir seletivamente por GUID via IWinPeGptLayoutEditor (sem CancellationToken). Na retomada de uma execução
        // interrompida logo após a exclusão, só resta WP_STAGE e não há o que apagar.
        var previousState = diskStates[step.DiskNumber.Value];
        diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.PartitionsWipedStagePreserved;
        if (step.PartitionIdsToDelete.Count > 0)
        {
            var deleteResult = await _gptLayoutEditor.DeletePartitionsExceptAsync(deleteRequest).ConfigureAwait(false);
            if (!deleteResult.IsSuccess)
            {
                // A falha pode vir antes da escrita do layout: só informar que o disco foi apagado se foi mesmo.
                var afterFailure = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
                if (afterFailure.IsSuccess
                    && afterFailure.Value is not null
                    && Win32WinPeGptLayoutEditor.ValidateExactPartitionSet(
                        afterFailure.Value,
                        deleteRequest,
                        char.ToUpperInvariant(step.StageVolumeLetter.Value),
                        out _).IsSuccess)
                {
                    diskStates[step.DiskNumber.Value] = previousState;
                }

                return deleteResult;
            }
        }

        // 3. Reler o snapshot e confirmar que SOMENTE WP_STAGE restou no disco.
        var onlyStageCheck = await WinPeDiskSettle.WaitAsync(
            _diskProbe,
            snapshot => Win32WinPeGptLayoutEditor.VerifyOnlyPreservedPartitionRemains(
                snapshot,
                step.DiskNumber.Value,
                preserveId.Value,
                char.ToUpperInvariant(step.StageVolumeLetter.Value)),
            _settleDelay,
            _timeProvider).ConfigureAwait(false);
        if (!onlyStageCheck.IsSuccess)
            return onlyStageCheck;

        // 4. Criar EFI/MSR/Windows no espaço livre antes de WP_STAGE (sem CLEAN e sem DELETE).
        var createScript = WinPeDiskpartScriptBuilder.BuildCreateGptOsLayoutPreservingStageScript(
            step.DiskNumber.Value,
            step.SystemPartitionMb.Value,
            step.SystemVolumeLetter.Value,
            step.WindowsVolumeLetter.Value);
        if (!createScript.IsSuccess || createScript.Value is null)
            return OperationResult.Fail(createScript.ErrorCode, createScript.Message!);

        var requiredVolumes = new[]
        {
            $"{step.SystemVolumeLetter.Value}:\\",
            $"{step.WindowsVolumeLetter.Value}:\\",
            $"{step.StageVolumeLetter.Value}:\\",
        };

        var createResult = await RunDiskpartAndVerifySnapshotAsync(
            createScript.Value,
            step.DiskNumber.Value,
            expectedMinPartitions: step.ExpectedMinimumPartitionsAfter,
            requiredVolumesOnDisk: requiredVolumes).ConfigureAwait(false);

        if (!createResult.IsSuccess)
            return createResult;

        diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.OsLayoutCreated;
        return OperationResult.Ok();
    }

    private async Task<OperationResult> ExecuteCleanAndCreateOsLayoutAsync(
        WinPePartitionStep step,
        WinPePartitionPlan plan,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (!step.DiskNumber.HasValue
            || !step.SystemPartitionMb.HasValue
            || !step.SystemVolumeLetter.HasValue
            || !step.WindowsVolumeLetter.HasValue)
        {
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para CleanAndCreateOsLayout.");
        }

        var script = WinPeDiskpartScriptBuilder.BuildCleanAndCreateGptOsLayoutScript(
            step.DiskNumber.Value,
            step.SystemPartitionMb.Value,
            step.RecoveryPartitionMb,
            step.SystemVolumeLetter.Value,
            step.WindowsVolumeLetter.Value,
            step.RecoveryVolumeLetter);
        if (!script.IsSuccess || script.Value is null)
            return OperationResult.Fail(script.ErrorCode, script.Message!);

        var targetState = plan.Strategy is WinPePartitionStrategyResolved.WipeThenDownload
            or WinPePartitionStrategyResolved.WipeThenDownloadFallback
            or WinPePartitionStrategyResolved.StageOnEmptyTargetDisk
            ? WinPeDiskExecutionState.WipedAwaitingDownload
            : WinPeDiskExecutionState.OsLayoutCreated;

        diskStates[step.DiskNumber.Value] = targetState;

        var requiredVolumes = new List<string>
        {
            $"{step.SystemVolumeLetter.Value}:\\",
            $"{step.WindowsVolumeLetter.Value}:\\",
        };
        if (step.RecoveryPartitionMb.HasValue && step.RecoveryVolumeLetter.HasValue)
            requiredVolumes.Add($"{step.RecoveryVolumeLetter.Value}:\\");

        var runResult = await RunDiskpartAndVerifySnapshotAsync(
            script.Value,
            step.DiskNumber.Value,
            expectedMinPartitions: step.ExpectedMinimumPartitionsAfter,
            requiredVolumesOnDisk: requiredVolumes,
            wipeTarget: WinPeDiskIdentity.FromDisk(plan.OsDisk)).ConfigureAwait(false);

        if (!runResult.IsSuccess)
            return runResult;

        diskStates[step.DiskNumber.Value] = targetState;
        return OperationResult.Ok();
    }

    private async Task<OperationResult> ExecuteCleanSecondaryDiskAsync(
        WinPePartitionStep step,
        WinPePartitionPlan plan,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (!step.DiskNumber.HasValue || string.IsNullOrWhiteSpace(step.VolumeLabel))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para disco secundário.");

        var script = WinPeDiskpartScriptBuilder.BuildCleanAndCreateGptSecondaryDataScript(
            step.DiskNumber.Value,
            step.VolumeLabel,
            step.SecondaryVolumeLetter);
        if (!script.IsSuccess || script.Value is null)
            return OperationResult.Fail(script.ErrorCode, script.Message!);

        var runResult = await RunDiskpartAndVerifySnapshotAsync(
            script.Value,
            step.DiskNumber.Value,
            expectedMinPartitions: step.ExpectedMinimumPartitionsAfter ?? 1,
            requiredVolumesOnDisk: [],
            wipeTarget: plan.SecondaryDisks.FirstOrDefault(d => d.DiskNumber == step.DiskNumber.Value) is { } secondary
                ? WinPeDiskIdentity.FromDisk(secondary)
                : null).ConfigureAwait(false);

        if (!runResult.IsSuccess)
            return runResult;

        diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Finalized;
        return OperationResult.Ok();
    }

    private async Task<OperationResult> ExecuteApplyImageAsync(
        WinPePartitionStep step,
        WinPeAutonomousConfig config,
        Dictionary<int, WinPeDiskExecutionState> diskStates,
        IProgress<OperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(step.ImagePath) || !step.WindowsVolumeLetter.HasValue)
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para ApplyImage.");

        var windowsRoot = $"{step.WindowsVolumeLetter.Value}:\\";
        // Antes de aplicar, o volume está vazio: o ScratchDir precisa ser criado, fora de \Windows.
        var scratchDir = Path.Combine(windowsRoot, "_WinProvisionScratch");
        _fileSystem.CreateDirectory(scratchDir);
        var editionId = config.Image.Source == WinPeImageSource.LocalMedia
            ? config.Image.Local.EditionId
            : config.Image.Download.EditionId;
        var editionIndex = config.Image.Source == WinPeImageSource.LocalMedia
            ? config.Image.Local.EditionIndex
            : null;

        var request = new WinPeImageApplyRequest(
            ImagePath: step.ImagePath,
            ApplyDirectory: windowsRoot,
            EditionId: editionId,
            EditionIndex: editionIndex,
            CompactOs: config.Disk.CompactOs,
            ScratchDirectory: scratchDir,
            SplitPartPaths: step.SplitPartPaths ?? []);

        var result = await _imageApplier.ApplyAsync(request, progress, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
            return result;

        try
        {
            _fileSystem.DeleteDirectory(scratchDir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sobra de pasta temporária não invalida a imagem já aplicada.
        }

        if (step.DiskNumber.HasValue)
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.ImageApplied;

        return OperationResult.Ok();
    }

    private sealed record FinalizeOutcome(bool StageRemoved, string? Warning);

    private async Task<OperationResult<FinalizeOutcome>> ExecuteFinalizeRemoveStageAsync(
        WinPePartitionStep step,
        Guid? stagePartitionId,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (!step.DiskNumber.HasValue || !step.StageVolumeLetter.HasValue || !step.WindowsVolumeLetter.HasValue)
            return OperationResults.Fail<FinalizeOutcome>(OperationErrorCode.InvalidArgument, "Parâmetros incompletos para remover WP_STAGE e estender.");

        // A letra sozinha não basta para apagar: ela precisa apontar para a WP_STAGE deste disco.
        var probe = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        var stageRoot = $"{char.ToUpperInvariant(step.StageVolumeLetter.Value)}:\\";
        var isStage = probe.IsSuccess
            && stagePartitionId is { } id && id != Guid.Empty
            && probe.Value?.Disks.FirstOrDefault(d => d.DiskNumber == step.DiskNumber.Value)?.Partitions?.Any(p =>
                p.PartitionId == id
                && string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(p.VolumeRoot), stageRoot, StringComparison.OrdinalIgnoreCase)) == true;
        if (!isStage)
        {
            return OperationResults.Fail<FinalizeOutcome>(
                OperationErrorCode.InvalidArgument,
                $"Segurança: o volume '{stageRoot}' não foi confirmado como a WP_STAGE do disco {step.DiskNumber.Value}; nada foi removido.");
        }

        var script = WinPeDiskpartScriptBuilder.BuildRemoveStageExtendAndCreateRecoveryScript(
            step.DiskNumber.Value,
            step.StageVolumeLetter.Value,
            step.WindowsVolumeLetter.Value,
            step.RecoveryPartitionMb,
            step.RecoveryVolumeLetter);
        if (!script.IsSuccess || script.Value is null)
            return OperationResults.Fail<FinalizeOutcome>(script.ErrorCode, script.Message!);

        var requiredVolumes = new List<string> { $"{step.WindowsVolumeLetter.Value}:\\" };
        if (step.RecoveryPartitionMb.HasValue && step.RecoveryVolumeLetter.HasValue)
            requiredVolumes.Add($"{step.RecoveryVolumeLetter.Value}:\\");

        var runResult = await RunDiskpartAndVerifySnapshotAsync(
            script.Value,
            step.DiskNumber.Value,
            expectedMinPartitions: step.ExpectedMinimumPartitionsAfter,
            requiredVolumesOnDisk: requiredVolumes).ConfigureAwait(false);

        if (runResult.IsSuccess)
        {
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Finalized;
            return OperationResults.Ok(new FinalizeOutcome(StageRemoved: true, Warning: null));
        }

        // O Windows já está aplicado: parar aqui deixaria o computador sem inicialização por causa de um ajuste de espaço
        // ou da Recovery. Só segue se o volume do Windows continuar confirmado no disco.
        var windowsRoot = $"{char.ToUpperInvariant(step.WindowsVolumeLetter.Value)}:\\";
        var after = await _diskProbe.ProbeAsync(CancellationToken.None).ConfigureAwait(false);
        var disk = after.Value?.Disks.FirstOrDefault(d => d.DiskNumber == step.DiskNumber.Value);
        if (!after.IsSuccess || disk is null || disk.HasProbeError || !IsVolumeOnDisk(after.Value!, disk, windowsRoot))
            return OperationResults.Fail<FinalizeOutcome>(runResult.ErrorCode, runResult.Message!, runResult.NativeExitCode);

        var removed = disk.Partitions?.All(p => p.PartitionId != stagePartitionId) == true;
        diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Finalized;
        return OperationResults.Ok(new FinalizeOutcome(
            removed,
            (removed
                ? "O Windows foi instalado, mas a extensão do volume ou a criação da partição Recovery não terminou."
                : "O Windows foi instalado, mas a partição temporária WP_STAGE não foi removida e ocupa espaço no disco.")
            + $" Motivo: {runResult.Message}"));
    }

    private OperationResult ExecuteCleanupStageFolder(
        WinPePartitionStep step,
        Dictionary<int, WinPeDiskExecutionState> diskStates)
    {
        if (string.IsNullOrWhiteSpace(step.DestinationDirectory))
            return OperationResult.Fail(OperationErrorCode.InvalidArgument, "Pasta de cache não informada para limpeza.");

        _fileSystem.DeleteDirectory(step.DestinationDirectory, recursive: true);
        if (step.DiskNumber.HasValue)
            diskStates[step.DiskNumber.Value] = WinPeDiskExecutionState.Finalized;

        return OperationResult.Ok();
    }

    /// <summary>
    /// Executa o script e relê os discos até confirmar o estado resultante. Com <paramref name="wipeTarget"/> (script que
    /// começa em <c>CLEAN</c> e por isso pode recomeçar do zero), uma falha do diskpart é repetida depois de confirmar
    /// de novo a identidade do disco.
    /// </summary>
    private async Task<OperationResult<WinPeDiskProbeSnapshot>> RunDiskpartAndVerifySnapshotAsync(
        string script,
        int diskNumber,
        int? expectedMinPartitions,
        IReadOnlyList<string> requiredVolumesOnDisk,
        WinPeDiskIdentity? wipeTarget = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            var run = await RunDiskpartAsync(script).ConfigureAwait(false);
            if (run.TimedOut)
            {
                return OperationResults.Fail<WinPeDiskProbeSnapshot>(
                    OperationErrorCode.Timeout,
                    $"diskpart.exe excedeu o tempo limite no disco {diskNumber}.");
            }

            if (run.ExitCode == 0)
                break;

            var failure = $"diskpart.exe falhou no disco {diskNumber} (código {run.ExitCode}): {WinPeToolOutput.Summarize(run)}";
            if (wipeTarget is null || attempt >= MaxWipeAttempts)
                return OperationResults.Fail<WinPeDiskProbeSnapshot>(OperationErrorCode.ProcessNonZeroExit, failure, run.ExitCode);

            _warn?.Invoke(diskNumber, $"{failure} Nova tentativa ({attempt + 1}/{MaxWipeAttempts}).");
            await Task.Delay(_settleDelay, _timeProvider).ConfigureAwait(false);

            // O número do disco pode ter mudado entre as tentativas: nunca repetir CLEAN sem conferir.
            var target = await WinPeDiskSettle.WaitAsync(
                _diskProbe,
                snapshot => WinPeDiskSelector.RevalidateTargets([wipeTarget], snapshot),
                _settleDelay,
                _timeProvider).ConfigureAwait(false);
            if (!target.IsSuccess)
                return OperationResults.Fail<WinPeDiskProbeSnapshot>(target.ErrorCode, $"{failure} {target.Message}", run.ExitCode);
        }

        return await WinPeDiskSettle.WaitAsync(
            _diskProbe,
            snapshot => VerifyDiskpartResult(snapshot, diskNumber, expectedMinPartitions, requiredVolumesOnDisk),
            _settleDelay,
            _timeProvider).ConfigureAwait(false);
    }

    /// <summary>
    /// Grava o script em arquivo temporário via <see cref="IWinPePartitionFileSystem"/>, executa
    /// <c>diskpart.exe /s &lt;arquivo&gt;</c> sem repassar <see cref="CancellationToken"/> (para não corromper a tabela no meio)
    /// e apaga o arquivo temporário.
    /// </summary>
    private async Task<ProcessRunResult> RunDiskpartAsync(string script)
    {
        var scriptPath = Path.Combine(_scriptTempDirectory, $"winpe-diskpart-{Guid.NewGuid():N}.txt");
        _fileSystem.CreateDirectory(_scriptTempDirectory);
        _fileSystem.WriteAllText(scriptPath, script);

        try
        {
            return await _processRunner.RunAsync(
                new ProcessRunOptions(
                    FileName: _diskpartPath,
                    Arguments: ["/s", scriptPath],
                    Timeout: DiskpartTimeout,
                    CloseStandardInput: true,
                    OemOutput: true),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                _fileSystem.DeleteFile(scriptPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static OperationResult VerifyDiskpartResult(
        WinPeDiskProbeSnapshot snapshot,
        int diskNumber,
        int? expectedMinPartitions,
        IReadOnlyList<string> requiredVolumesOnDisk)
    {
        var disk = snapshot.Disks.FirstOrDefault(d => d.DiskNumber == diskNumber);
        if (disk is null)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"diskpart.exe retornou 0, mas o disco {diskNumber} não apareceu no snapshot pós-execução.");
        }

        if (disk.HasProbeError)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"diskpart.exe retornou 0, mas a releitura do disco {diskNumber} reportou erro: {disk.ProbeError}");
        }

        if (disk.PartitionStyle != WinPeDiskPartitionStyle.Gpt)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"diskpart.exe retornou 0, mas o disco {diskNumber} ficou em '{disk.PartitionStyle}' em vez de GPT.");
        }

        if (expectedMinPartitions.HasValue && disk.PartitionCount < expectedMinPartitions.Value)
        {
            return OperationResult.Fail(
                OperationErrorCode.Unknown,
                $"diskpart.exe retornou 0, mas o disco {diskNumber} possui {disk.PartitionCount} partição(ões) (esperado >= {expectedMinPartitions.Value}).");
        }

        foreach (var requiredRoot in requiredVolumesOnDisk)
        {
            var normalized = WinPeDiskSelector.NormalizeVolumeRoot(requiredRoot);
            if (normalized is not null && !IsVolumeOnDisk(snapshot, disk, normalized))
            {
                return OperationResult.Fail(
                    OperationErrorCode.Unknown,
                    $"diskpart.exe retornou 0, mas o volume esperado '{normalized}' não foi confirmado no disco {diskNumber}.");
            }
        }

        return OperationResult.Ok();
    }

    private static bool IsVolumeOnDisk(WinPeDiskProbeSnapshot snapshot, WinPeDiskInfo disk, string normalizedRoot) =>
        disk.VolumeRoots.Any(r =>
            string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(r), normalizedRoot, StringComparison.OrdinalIgnoreCase))
        || snapshot.Volumes.Any(v =>
            string.Equals(WinPeDiskSelector.NormalizeVolumeRoot(v.RootPath), normalizedRoot, StringComparison.OrdinalIgnoreCase)
            && v.DiskNumbers.Contains(disk.DiskNumber));

    private static string BuildStateSummary(
        WinPePartitionPlan plan,
        IReadOnlyDictionary<int, WinPeDiskExecutionState> diskStates,
        bool stagePreserved,
        WinPePartitionStepKind? failedStep,
        string reason)
    {
        var sb = new StringBuilder();
        sb.Append(failedStep.HasValue
            ? $"Interrompido em '{failedStep.Value}': {reason} "
            : $"{reason} ");

        sb.Append("Estado dos discos: ");
        var entries = diskStates
            .OrderBy(kv => kv.Key)
            .Select(kv => $"Disco {kv.Key}={DescribeState(kv.Value)}");
        sb.Append(string.Join("; ", entries));
        sb.Append('.');

        if (stagePreserved)
            sb.Append(" Partição WP_STAGE foi preservada intacta para retomada.");

        return sb.ToString();
    }

    private static string DescribeState(WinPeDiskExecutionState state) => state switch
    {
        WinPeDiskExecutionState.Intact => "intacto (nenhuma partição alterada)",
        WinPeDiskExecutionState.DownloadingToExistingVolume => "intacto (download temporário em partição existente)",
        WinPeDiskExecutionState.StagePartitionCreated => "partição existente reduzida e WP_STAGE criada (Windows antigo preservado)",
        WinPeDiskExecutionState.StageImageVerified => "WP_STAGE criada com ESD validado (Windows antigo preservado)",
        WinPeDiskExecutionState.PartitionsWipedStagePreserved => "partições antigas removidas/alteradas; WP_STAGE preservada",
        WinPeDiskExecutionState.OsLayoutCreated => "layout GPT criado (EFI/MSR/Windows prontos)",
        WinPeDiskExecutionState.WipedAwaitingDownload => "limpo e formatado em GPT aguardando download/aplicação",
        WinPeDiskExecutionState.ImageApplied => "imagem aplicada em W:\\ (aguardando finalização)",
        WinPeDiskExecutionState.Finalized => "finalizado",
        _ => state.ToString(),
    };
}
