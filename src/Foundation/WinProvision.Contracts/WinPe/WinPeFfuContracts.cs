using System.Text.Json.Serialization;
using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Desfecho do backup FFU antes de qualquer alteração no disco.</summary>
public enum WinPeFfuBackupOutcome
{
    Captured,
    SkippedDisabled,
    SkippedEmptyDisk,
    SkippedAfterFailure,
    Aborted,
}

/// <summary>Propriedades do volume ou compartilhamento de destino do backup FFU.</summary>
public sealed record WinPeFfuDestinationVolumeInfo(
    string RootPath,
    string? FileSystem,
    long? AvailableFreeBytes,
    bool IsNetworkShare,
    bool IsReadOnly = false);

/// <summary>Estado de bloqueadores de captura FFU no disco do Windows (BitLocker, VSS e uso estimado).</summary>
public sealed record WinPeFfuDiskGuardStatus(
    bool HasBitLocker,
    bool HasActiveVss,
    long? EstimatedUsedBytes = null,
    string? BitLockerDetail = null,
    string? VssDetail = null);

/// <summary>Parâmetros para captura de backup FFU do disco do Windows antes de formatar.</summary>
public sealed record WinPeFfuBackupRequest(
    WinPeAutonomousConfig Config,
    WinPeDiskProbeSnapshot Snapshot,
    WinPeDiskSelectionPlan DiskPlan,
    string? ExternalDestinationRoot = null,
    string? ImageName = null,
    string? ImageDescription = null);

/// <summary>Registro de um arquivo gerado pelo backup FFU no manifesto.</summary>
public sealed record WinPeFfuBackupFileEntry(
    string FileName,
    long SizeBytes,
    string? Sha256);

/// <summary>Manifesto gravado em <c>backup-manifest.json</c> junto à imagem FFU.</summary>
/// <remarks>Usa <c>set</c>: compatível com geração de código JSON NativeAOT preservando padrões.</remarks>
public sealed record WinPeFfuBackupManifest
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "backup-manifest.json";

    [JsonRequired]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string CapturedAtUtc { get; set; } = string.Empty;

    [JsonRequired]
    public Guid MediaId { get; set; }

    public int SourceDiskNumber { get; set; }
    public string? SourceDiskModel { get; set; }
    public string? SourceDiskSerial { get; set; }
    public long SourceDiskSizeBytes { get; set; }
    public WinPeFfuCompression Compression { get; set; } = WinPeFfuCompression.Default;
    public int? SplitSizeMb { get; set; }
    public IReadOnlyList<WinPeFfuBackupFileEntry> Files { get; set; } = [];
}

/// <summary>Resultado consolidado da etapa de backup FFU.</summary>
public sealed record WinPeFfuBackupResult(
    WinPeFfuBackupOutcome Outcome,
    bool BackupCreated,
    bool ShouldProceedWithoutBackup,
    IReadOnlyList<string> OutputFilePaths,
    IReadOnlyList<string> Warnings,
    string? OutputDirectory = null,
    string? PrimaryImagePath = null,
    string? Sha256FilePath = null,
    string? ManifestPath = null,
    WinPeFfuBackupManifest? Manifest = null,
    long? CapturedBytes = null,
    string? FailureReason = null);

/// <summary>Sonda pré-condições de captura FFU no disco de origem e no volume de destino.</summary>
public interface IWinPeFfuEnvironmentProbe
{
    Task<OperationResult<WinPeFfuDiskGuardStatus>> InspectSourceDiskAsync(
        WinPeDiskInfo osDisk,
        CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeFfuDestinationVolumeInfo>> InspectDestinationAsync(
        string destinationPath,
        bool isNetworkShare,
        CancellationToken cancellationToken = default);
}

/// <summary>Abstração de sistema de arquivos para o serviço de backup FFU (testável 100% com fakes).</summary>
public interface IWinPeFfuFileSystem
{
    bool DirectoryExists(string path);
    bool FileExists(string path);
    void CreateDirectory(string path);
    long GetFileLength(string path);
    void MoveFile(string sourcePath, string destinationPath, bool overwrite = false);
    void DeleteFile(string path);
    IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern);
    void WriteAllText(string path, string content);
    Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Serviço de backup FFU do disco do Windows antes de qualquer alteração em disco.</summary>
public interface IWinPeFfuBackupService
{
    Task<OperationResult<WinPeFfuBackupResult>> CaptureAsync(
        WinPeFfuBackupRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
