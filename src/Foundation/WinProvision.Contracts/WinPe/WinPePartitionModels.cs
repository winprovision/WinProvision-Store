using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Estado persistido em <c>T:\_WinProvisionStage\stage-state.json</c> para retomada após queda de energia.</summary>
/// <remarks>Usa <c>set</c> para preservar padrões no gerador de JSON NativeAOT.</remarks>
public sealed record WinPeStageState
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFolderName = "_WinProvisionStage";
    public const string DefaultStateFileName = "stage-state.json";
    public const string DefaultStageLabel = "WP_STAGE";

    [JsonRequired]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonRequired]
    public Guid MediaId { get; set; }

    [JsonRequired]
    public string EsdFileName { get; set; } = string.Empty;

    [JsonRequired]
    public string Hash { get; set; } = string.Empty;

    [JsonRequired]
    public long SizeBytes { get; set; }

    public int TargetDiskNumber { get; set; }
    public string? TargetDiskSerial { get; set; }
    public string? TargetDiskModel { get; set; }
    public Guid? StagePartitionId { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
}

/// <summary>Metadados de uma partição GPT existente no disco alvo, identificada pelo seu <see cref="PartitionId"/>.</summary>
public sealed record WinPeExistingPartitionInfo(
    Guid PartitionId,
    long SizeBytes,
    string? VolumeRoot = null,
    string? FileSystem = null,
    string? VolumeLabel = null,
    bool HasBitLocker = false,
    int? MaxShrinkableMb = null,
    long? AvailableFreeBytes = null)
{
    public bool IsNtfs => string.Equals(FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Partição <c>WP_STAGE</c> íntegra detectada no disco alvo para retomada após queda de energia.</summary>
public sealed record WinPeStageRecoveryInfo(
    int DiskNumber,
    Guid StagePartitionId,
    char StageVolumeLetter,
    string StageFolderPath,
    string ImageFilePath,
    WinPeStageState State);

/// <summary>Entradas pré-verificadas (sem E/S) entregues ao planejador puro de particionamento.</summary>
public sealed record WinPePartitionPlanningContext(
    WinPeDiskSelectionContext SelectionContext,
    bool NetworkVerified = false,
    WindowsImage? DownloadImage = null,
    WinPeLocalImageMatch? LocalImage = null,
    IReadOnlyList<WinPeExistingPartitionInfo>? OsDiskExistingPartitions = null,
    WinPeStageRecoveryInfo? StageRecovery = null,
    bool HasBitLockerOnOsDisk = false);

/// <summary>Estratégia concreta resolvida pelo planejador de particionamento.</summary>
public enum WinPePartitionStrategyResolved
{
    LocalMedia,
    StageOnTargetDisk,
    StageOnTargetDiskResume,
    StageOnEmptyTargetDisk,
    WipeThenDownload,
    WipeThenDownloadFallback,
}

/// <summary>Tipos de passos produzidos pelo planejador puro e aplicados pelo executor.</summary>
public enum WinPePartitionStepKind
{
    VerifyLocalImage,
    DownloadImage,
    Countdown,
    RevalidateTarget,
    ShrinkAndCreateStagePartition,
    StageImageToPartition,
    SelectiveDeleteAndCreateOsLayout,
    CleanAndCreateOsLayout,
    CleanAndCreateSecondaryDataDisk,
    ApplyImage,
    FinalizeRemoveStageAndExtend,
    CleanupStageFolder,
}

/// <summary>Passo tipado e validado de um plano de particionamento.</summary>
public sealed record WinPePartitionStep(
    WinPePartitionStepKind Kind,
    string Description,
    bool IsDestructive,
    int? DiskNumber = null,
    WinPeDiskIdentity? ExpectedTarget = null,
    Guid? TargetPartitionId = null,
    Guid? PreservePartitionId = null,
    IReadOnlyList<Guid>? PartitionIdsToDelete = null,
    char? SourceVolumeLetter = null,
    int? SizeMb = null,
    int? SystemPartitionMb = null,
    int? RecoveryPartitionMb = null,
    char? SystemVolumeLetter = null,
    char? WindowsVolumeLetter = null,
    char? StageVolumeLetter = null,
    char? RecoveryVolumeLetter = null,
    char? SecondaryVolumeLetter = null,
    string? VolumeLabel = null,
    string? SourcePath = null,
    string? DestinationDirectory = null,
    string? ImagePath = null,
    IReadOnlyList<string>? SplitPartPaths = null,
    WindowsImage? DownloadImage = null,
    int? CountdownSeconds = null,
    string? ExpectedHash = null,
    long? ExpectedSizeBytes = null,
    int? ExpectedMinimumPartitionsAfter = null,
    string? ExpectedVolumeRootAfter = null);

/// <summary>Plano imutável e ordenado gerado pelo planejador puro antes de qualquer ação em disco.</summary>
public sealed record WinPePartitionPlan(
    WinPePartitionStrategyResolved Strategy,
    WinPeDiskInfo OsDisk,
    IReadOnlyList<WinPeDiskInfo> SecondaryDisks,
    WinPePartitionLayout ResolvedLayout,
    int RequiredStageMb,
    IReadOnlyList<WinPePartitionStep> Steps,
    IReadOnlyList<string> Warnings,
    Guid? StagePartitionId = null,
    char? StageVolumeLetter = null);

/// <summary>Estado rastreado do disco durante a execução, usado em logs de erro e cancelamento.</summary>
public enum WinPeDiskExecutionState
{
    Intact,
    DownloadingToExistingVolume,
    StagePartitionCreated,
    StageImageVerified,
    PartitionsWipedStagePreserved,
    OsLayoutCreated,
    WipedAwaitingDownload,
    ImageApplied,
    Finalized,
}

/// <summary>Entrada estruturada de log emitida durante o particionamento.</summary>
public sealed record WinPePartitionLogEntry(
    DateTimeOffset TimestampUtc,
    string Level,
    WinPePartitionStepKind? StepKind,
    int? DiskNumber,
    WinPeDiskExecutionState DiskState,
    string Message);

/// <summary>Relatório final da execução do plano de particionamento.</summary>
public sealed record WinPePartitionExecutionResult(
    bool Succeeded,
    WinPePartitionStrategyResolved Strategy,
    WinPeDiskExecutionState FinalOsDiskState,
    IReadOnlyDictionary<int, WinPeDiskExecutionState> DiskStates,
    WinPePartitionStepKind? LastCompletedStep,
    WinPePartitionStepKind? FailedStep,
    bool StagePreserved,
    string StateSummary,
    IReadOnlyList<WinPePartitionLogEntry> Logs,
    // Só o motivo, sem o estado dos discos que o resumo traz junto.
    string? FailureReason = null,
    // Windows aplicado, mas a remoção de WP_STAGE, a extensão ou a Recovery não terminou.
    string? FinalizeWarning = null);

/// <summary>Requisição para exclusão seletiva de partições GPT por GUID preservando apenas <see cref="PreservePartitionId"/>.</summary>
public sealed record WinPeSelectiveDeleteGptRequest(
    int DiskNumber,
    Guid PreservePartitionId,
    char PreserveVolumeLetter,
    IReadOnlyList<Guid> ExpectedOldPartitionIds);

/// <summary>
/// Editor de tabela de partições GPT (Win32 <c>IOCTL_DISK_SET_DRIVE_LAYOUT_EX</c> + <c>IOCTL_DISK_UPDATE_PROPERTIES</c>)
/// para exclusão seletiva por GUID sem depender de numeração volátil do <c>diskpart</c>.
/// </summary>
public interface IWinPeGptLayoutEditor
{
    /// <summary>
    /// Remove todas as partições GPT exceto <see cref="WinPeSelectiveDeleteGptRequest.PreservePartitionId"/>,
    /// desmontando os volumes removidos antes. Não aceita cancelamento no meio da escrita.
    /// </summary>
    Task<OperationResult> DeletePartitionsExceptAsync(WinPeSelectiveDeleteGptRequest request);
}

/// <summary>Requisição tipada para aplicação de imagem Windows (DISM) executada por implementação externa.</summary>
public sealed record WinPeImageApplyRequest(
    string ImagePath,
    string ApplyDirectory,
    string? EditionId,
    int? EditionIndex,
    bool CompactOs,
    string ScratchDirectory,
    IReadOnlyList<string> SplitPartPaths);

/// <summary>Interface para aplicação de imagem via DISM (implementação real fica fora do motor de particionamento).</summary>
public interface IWinPeImageApplier
{
    Task<OperationResult> ApplyAsync(
        WinPeImageApplyRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Edições dentro de uma imagem, para mostrar a escolha antes de apagar qualquer disco.</summary>
    Task<OperationResult<IReadOnlyList<WinPeImageEdition>>> ListEditionsAsync(
        string imagePath,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResults.Fail<IReadOnlyList<WinPeImageEdition>>(OperationErrorCode.NotSupported, "Listagem de edições indisponível."));
}

/// <summary>Interface para contagem regressiva cancelável antes de qualquer ação destrutiva.</summary>
public interface IWinPeCountdownGuard
{
    Task<OperationResult> WaitAsync(
        int seconds,
        WinPePartitionPlan plan,
        CancellationToken cancellationToken = default);
}

/// <summary>Abstração de sistema de arquivos para staging, scripts temporários, verificação de hash e recuperação sem I/O real em testes.</summary>
public interface IWinPePartitionFileSystem
{
    bool DirectoryExists(string path);
    bool FileExists(string path);
    void CreateDirectory(string path);
    string? ReadAllText(string path);
    byte[]? ReadAllBytes(string path);
    void WriteAllText(string path, string content);
    Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default);
    void DeleteFile(string path);
    void DeleteDirectory(string path, bool recursive);
    long GetFileLength(string path);
    long? GetAvailableFreeSpace(string volumeRoot);
    Task<string> ComputeHashHexAsync(string path, bool useSha256, CancellationToken cancellationToken = default);
}
