using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Opções de execução do agente autônomo <c>winpe-agent.exe</c>.</summary>
public sealed record WinPeAgentOptions(
    bool DryRun = false,
    string? ExplicitConfigPath = null,
    string? LogDirectory = null,
    string? SystemDirectory = null,
    string? ToolsDirectory = null,
    // Em nova tentativa, o disco já pode estar alterado: capturar de novo não serviria como backup.
    bool SkipFfuBackup = false);

/// <summary>Configuração carregada e validada a partir de uma mídia WinPE.</summary>
public sealed record WinPeLoadedMediaConfig(
    string MediaRoot,
    string ConfigPath,
    string? ManifestPath,
    WinPeAutonomousConfig Config,
    string? AnswerFilePath,
    IReadOnlyList<string> Warnings);

/// <summary>Partições reais coletadas do disco do Windows antes do planejamento.</summary>
public sealed record WinPeOsPartitionsSnapshot(
    IReadOnlyList<WinPeExistingPartitionInfo> Partitions,
    bool HasBitLockerOnOsDisk,
    IReadOnlyList<string> Warnings);

/// <summary>Requisição para a etapa de pós-aplicação após o <c>DISM /Apply-Image</c>.</summary>
public sealed record WinPePostApplyRequest(
    WinPeAutonomousConfig Config,
    WinPeDiskSelectionPlan DiskPlan,
    WinPeDiskProbeSnapshot PostPartitionSnapshot,
    string MediaRoot,
    string? AnswerFilePath,
    char SystemVolumeLetter = 'S',
    char WindowsVolumeLetter = 'W',
    char? RecoveryVolumeLetter = 'R');

/// <summary>Resultado consolidado da etapa de pós-aplicação.</summary>
public sealed record WinPePostApplyResult(
    bool BootConfigured,
    bool WinReConfigured,
    IReadOnlyList<string> AnswerFileDestinations,
    bool MediaStampWritten,
    string? MediaStampPath,
    IReadOnlyList<string> Warnings);

/// <summary>Registro estruturado gravado em <c>winprovision-pe.jsonl</c> (NativeAOT, sem segredos).</summary>
public sealed record WinPeAgentLogRecord
{
    public string TimestampUtc { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>Resultado final de uma execução do orquestrador do agente WinPE.</summary>
public sealed record WinPeAgentRunResult(
    bool Succeeded,
    bool DryRun,
    int ExitCode,
    string Message,
    WinPeLoadedMediaConfig? LoadedConfig = null,
    WinPeDiskSelectionPlan? DiskPlan = null,
    WinPePartitionPlan? PartitionPlan = null,
    WinPeFfuBackupResult? FfuResult = null,
    WinPePartitionExecutionResult? PartitionExecution = null,
    WinPePostApplyResult? PostApply = null,
    WinPePostInstallAction? ExecutedPowerAction = null,
    IReadOnlyList<string>? Warnings = null,
    string? LogFilePath = null,
    string? CopiedWindowsLogPath = null,
    // Numa falha: o motivo sozinho e o que aconteceu com o disco nesta tentativa.
    string? Reason = null,
    string? DiskState = null);

/// <summary>Abstração do ambiente de runtime WinPE para testes determinísticos com fakes.</summary>
public interface IWinPeRuntimeEnvironment
{
    bool IsWinPe { get; }
    bool? IsOnBattery { get; }
    string SystemDirectory { get; }
    string DefaultLogDirectory { get; }
    string? DismLogPath { get; }
    IReadOnlyList<string> GetMountedVolumeRoots();
}

/// <summary>Coleta metadados reais das partições do disco alvo do SO (rótulo, letra, NTFS, espaço livre, SHRINK QUERYMAX e BitLocker).</summary>
public interface IWinPeOsPartitionCollector
{
    Task<OperationResult<WinPeOsPartitionsSnapshot>> CollectAsync(
        WinPeDiskInfo osDisk,
        CancellationToken cancellationToken = default);
}

/// <summary>Executa as etapas de pós-aplicação no Windows recém-aplicado (boot UEFI, WinRE, unattend, drivers, $OEM$ e carimbo).</summary>
public interface IWinPePostApplyService
{
    Task<OperationResult<WinPePostApplyResult>> ApplyAsync(
        WinPePostApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Executa a ação final de energia configurada (reiniciar, desligar ou permanecer no WinPE).</summary>
public interface IWinPePowerActionService
{
    Task<OperationResult> ExecuteAsync(
        WinPePostInstallAction action,
        int countdownSeconds,
        bool pauseBeforeReboot,
        CancellationToken cancellationToken = default);
}

/// <summary>Abstração de console para saída humana e leitura de cancelamento sem depender de TTY real em testes.</summary>
public interface IWinPeConsole
{
    void WriteLine(string message);
    void Write(string message);
    bool IsInputRedirected { get; }
    bool KeyAvailable { get; }
    ConsoleKeyInfo ReadKey(bool intercept);
}
