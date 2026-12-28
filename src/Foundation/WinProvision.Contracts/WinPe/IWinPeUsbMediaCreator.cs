using WinProvision.Contracts.Operations;

namespace WinProvision.Contracts.WinPe;

/// <summary>Motivo pelo qual um disco físico não é elegível para gravação da mídia USB WinPE.</summary>
public enum WinPeUsbRejectionReason
{
    NonUsbBus,
    ProbeError,
    VolumeProbeError,
    AmbiguousDiskInventory,
    SystemDiskNotIdentified,
    SystemBootPartitionNotIdentified,
    Offline,
    ReadOnly,
    ContainsWindowsVolume,
    ContainsSystemOrBootPartition,
    ContainsMediaDirectory,
    ContainsExecutableDirectory,
    ContainsTempDirectory,
    MultiDiskVolume,
    TooSmall,
    ExceedsDefaultSizeLimit,
    ExceedsMbrLimit,
}

/// <summary>Disco físico avaliado como candidato para criação do pendrive WinPE de duas partições.</summary>
public sealed record WinPeUsbDiskCandidate(
    int DiskNumber,
    string? Model,
    string? SerialNumber,
    long SizeBytes,
    WinPeStorageBusType BusType,
    bool IsRemovableMedia,
    IReadOnlyList<string> VolumeRoots,
    bool IsEligible,
    IReadOnlyList<WinPeUsbRejectionReason> RejectionReasons,
    string? RejectionReason);

/// <summary>Parâmetros para criação do pendrive WinPE de duas partições (FAT32 + NTFS).</summary>
public sealed record WinPeUsbMediaCreationRequest(
    string MediaDirectory,
    int DiskNumber,
    string? ExpectedModel,
    string? ExpectedSerial,
    long ExpectedSizeBytes,
    bool ConfirmErase,
    bool AllowLargeDisk = false);

/// <summary>Resultado da criação e verificação do pendrive WinPE de duas partições.</summary>
public sealed record WinPeUsbMediaCreationResult(
    int DiskNumber,
    string Fat32VolumeRoot,
    string NtfsVolumeRoot,
    int BootFilesCopied,
    int DataFilesCopied,
    long TotalBytesCopied,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Lista discos candidatos com critérios restritivos de segurança e grava a mídia WinPE autônoma em um
/// pendrive USB de duas partições (FAT32 para boot UEFI e NTFS para dados/imagens), verificando tamanho
/// e SHA-256 de cada arquivo copiado. Exige processo já elevado.
/// </summary>
public interface IWinPeUsbMediaCreator
{
    Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(
        bool allowLargeDisk = false,
        string? mediaDirectory = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(
        WinPeUsbMediaCreationRequest request,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
