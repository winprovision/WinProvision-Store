using System.Text.Json.Serialization;

namespace WinProvision.Contracts.WinPe;

/// <summary>Barramento de armazenamento conforme <c>STORAGE_BUS_TYPE</c> do Windows SDK (<c>winioctl.h</c>).</summary>
public enum WinPeStorageBusType
{
    Unknown = 0,
    Scsi = 1,
    Atapi = 2,
    Ata = 3,
    Ieee1394 = 4,
    Ssa = 5,
    Fibre = 6,
    Usb = 7,
    Raid = 8,
    Iscsi = 9,
    Sas = 10,
    Sata = 11,
    Sd = 12,
    Mmc = 13,
    Virtual = 14,
    FileBackedVirtual = 15,
    Spaces = 16,
    Nvme = 17,
    Scm = 18,
    Ufs = 19,
    NvmeOf = 20,
}

/// <summary>Classe de mídia derivada do barramento e do seek penalty.</summary>
public enum WinPeDiskMediaKind
{
    Unknown = 0,
    Nvme = 1,
    SataSsd = 2,
    Hdd = 3,
}

/// <summary>Estilo de tabela de partições reportado por <c>IOCTL_DISK_GET_DRIVE_LAYOUT_EX</c>.</summary>
public enum WinPeDiskPartitionStyle
{
    Raw = 0,
    Mbr = 1,
    Gpt = 2,
    Unknown = 3,
}

/// <summary>Tipo de firmware lido de <c>PEFirmwareType</c> (<c>0x1</c> = BIOS, <c>0x2</c> = UEFI).</summary>
public enum WinPeFirmwareType
{
    Unknown = 0,
    Bios = 1,
    Uefi = 2,
}

/// <summary>Motivos pelos quais um disco é protegido contra formatação.</summary>
public enum WinPeDiskProtectionReason
{
    UsbBus,
    SdBus,
    MmcBus,
    RemovableMedia,
    FileBackedVirtualBus,
    VirtualBus,
    IscsiBus,
    BootRamdiskSource,
    ConfigMedia,
    LocalImageSource,
    FfuDestination,
    MultiDiskVolume,
    ReadOnly,
    Offline,
    UnsupportedBus,
}

/// <summary>Volume montado no WinPE e os discos físicos subjacentes obtidos via <c>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS</c>.</summary>
public sealed record WinPeVolumeInfo(
    string RootPath,
    IReadOnlyList<int> DiskNumbers,
    string? ProbeError = null)
{
    public bool HasProbeError => !string.IsNullOrWhiteSpace(ProbeError);
    public bool SpansMultipleDisks => DiskNumbers.Count > 1;
}

/// <summary>Partição GPT/MBR individual sondada via <c>IOCTL_DISK_GET_DRIVE_LAYOUT_EX</c>.</summary>
public sealed record WinPeDiskPartitionEntry(
    int PartitionNumber,
    Guid PartitionId,
    Guid PartitionType,
    long StartingOffsetBytes,
    long LengthBytes,
    string? VolumeRoot = null);

/// <summary>Informações de um disco físico sondado via Win32 IOCTL.</summary>
public sealed record WinPeDiskInfo(
    int DiskNumber,
    string? Model,
    string? SerialNumber,
    long SizeBytes,
    WinPeStorageBusType BusType,
    bool IsRemovableMedia,
    bool? IncursSeekPenalty,
    bool? TrimEnabled,
    bool IsReadOnly,
    bool IsOffline,
    WinPeDiskPartitionStyle PartitionStyle,
    int PartitionCount,
    IReadOnlyList<string> VolumeRoots,
    string? ProbeError = null,
    IReadOnlyList<WinPeDiskPartitionEntry>? Partitions = null,
    int BytesPerSector = 512)
{
    public bool HasProbeError => !string.IsNullOrWhiteSpace(ProbeError);

    /// <summary>Verdadeiro quando o disco é removível ou está em barramento USB/SD/MMC.</summary>
    public bool IsRemovableOrExternalBus =>
        IsRemovableMedia
        || BusType is WinPeStorageBusType.Usb or WinPeStorageBusType.Sd or WinPeStorageBusType.Mmc;

    public WinPeDiskMediaKind MediaKind => ClassifyMediaKind(BusType, IncursSeekPenalty);

    /// <summary>Lista de permissão de barramentos internos elegíveis para instalação.</summary>
    public static bool IsEligibleInternalBus(WinPeStorageBusType busType) =>
        busType is WinPeStorageBusType.Nvme
            or WinPeStorageBusType.Sata
            or WinPeStorageBusType.Ata
            or WinPeStorageBusType.Scsi
            or WinPeStorageBusType.Sas
            or WinPeStorageBusType.Raid;

    /// <summary>
    /// Classifica a mídia: fora da lista de permissão é sempre Unknown; NVMe pelo barramento
    /// (exceto conflito com seek penalty = true); nos demais elegíveis, SSD vs HD pelo seek penalty.
    /// </summary>
    public static WinPeDiskMediaKind ClassifyMediaKind(WinPeStorageBusType busType, bool? incursSeekPenalty)
    {
        if (!IsEligibleInternalBus(busType))
            return WinPeDiskMediaKind.Unknown;

        if (busType == WinPeStorageBusType.Nvme)
        {
            return incursSeekPenalty == true
                ? WinPeDiskMediaKind.Unknown
                : WinPeDiskMediaKind.Nvme;
        }

        return incursSeekPenalty switch
        {
            false => WinPeDiskMediaKind.SataSsd,
            true => WinPeDiskMediaKind.Hdd,
            null => WinPeDiskMediaKind.Unknown,
        };
    }
}

/// <summary>Fotografia imutável de discos, volumes e firmware retornada por <see cref="IWinPeDiskProbe"/>.</summary>
public sealed record WinPeDiskProbeSnapshot(
    WinPeFirmwareType FirmwareType,
    string? BootRamdiskSourceDrive,
    IReadOnlyList<WinPeDiskInfo> Disks,
    IReadOnlyList<WinPeVolumeInfo> Volumes);

/// <summary>Entradas contextuais (sem E/S) informadas ao seletor de discos.</summary>
public sealed record WinPeDiskSelectionContext(
    string? ConfigMediaRoot = null,
    string? LocalImageSourceRoot = null,
    string? FfuDestinationRoot = null,
    int? ChosenOsDiskNumber = null);

/// <summary>Identidade imutável de um disco alvo para revalidação imediatamente antes de apagar.</summary>
public sealed record WinPeDiskIdentity(
    int DiskNumber,
    string? SerialNumber,
    string? Model,
    long SizeBytes)
{
    public static WinPeDiskIdentity FromDisk(WinPeDiskInfo disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return new(disk.DiskNumber, disk.SerialNumber, disk.Model, disk.SizeBytes);
    }
}

/// <summary>Disco protegido contra formatação acompanhado de todos os motivos detectados.</summary>
public sealed record WinPeProtectedDisk(
    WinPeDiskInfo Disk,
    IReadOnlyList<WinPeDiskProtectionReason> Reasons,
    string Summary);

/// <summary>Plano determinístico de seleção de discos produzido antes de qualquer ação destrutiva.</summary>
public sealed record WinPeDiskSelectionPlan(
    WinPeDiskInfo OsDisk,
    IReadOnlyList<WinPeDiskInfo> DisksToWipe,
    IReadOnlyList<WinPeDiskInfo> SecondaryDisksToWipe,
    IReadOnlyList<WinPeProtectedDisk> ProtectedDisks,
    IReadOnlyList<WinPeDiskInfo> UntouchedDisks,
    WinPePartitionLayout ResolvedLayout,
    IReadOnlyList<WinPeDiskIdentity> ExpectedTargets);

/// <summary>Marcador gravado no disco instalado para bloquear reinstalação repetida pela mesma mídia.</summary>
public sealed record WinPeMediaStamp
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultRelativePath = @"Windows\Panther\winprovision-media-stamp.json";

    [JsonRequired]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonRequired]
    public Guid MediaId { get; set; }

    public string InstalledAtUtc { get; set; } = string.Empty;
    public int? DiskNumber { get; set; }
    public string? DiskSerialNumber { get; set; }
}

/// <summary>Resultado da verificação do marcador de reinstalação repetida em um disco alvo.</summary>
public sealed record WinPeRepeatInstallCheckResult(
    bool IsBlocked,
    string? MatchedStampPath = null,
    WinPeMediaStamp? ExistingStamp = null,
    string? Reason = null);
