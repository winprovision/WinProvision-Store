using System.Buffers.Binary;
using System.Text;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeDiskSelectorTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private static readonly WinPeDiskSelectionContext DefaultIsoContext = new(ConfigMediaRoot: "M:\\");
    private static readonly WinPeVolumeInfo DefaultIsoMediaVolume = new("M:\\", []);

    private static WinPeDiskInfo MakeDisk(
        int number,
        WinPeStorageBusType busType = WinPeStorageBusType.Nvme,
        bool? seekPenalty = false,
        long sizeGb = 500,
        bool removable = false,
        bool readOnly = false,
        bool offline = false,
        WinPeDiskPartitionStyle layout = WinPeDiskPartitionStyle.Gpt,
        int partitions = 0,
        string? model = null,
        string? serial = null,
        IReadOnlyList<string>? volumeRoots = null,
        string? probeError = null) =>
        new(
            DiskNumber: number,
            Model: model ?? $"Disk-{number}",
            SerialNumber: serial,
            SizeBytes: sizeGb * GiB,
            BusType: busType,
            IsRemovableMedia: removable,
            IncursSeekPenalty: seekPenalty,
            TrimEnabled: seekPenalty == false ? true : null,
            IsReadOnly: readOnly,
            IsOffline: offline,
            PartitionStyle: layout,
            PartitionCount: partitions,
            VolumeRoots: volumeRoots ?? [],
            ProbeError: probeError);

    private static WinPeDiskProbeSnapshot MakeSnapshot(
        IReadOnlyList<WinPeDiskInfo> disks,
        IReadOnlyList<WinPeVolumeInfo>? volumes = null,
        WinPeFirmwareType firmware = WinPeFirmwareType.Uefi,
        string? bootRamdiskSourceDrive = null) =>
        new(firmware, bootRamdiskSourceDrive, disks, volumes ?? [DefaultIsoMediaVolume]);

    [Fact]
    public void MediaClassificationMatchesRealHardwareReferences()
    {
        // Referência real: NVMe = bus 17, seekPenalty 0.
        var nvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false);
        Assert.Equal(WinPeDiskMediaKind.Nvme, nvme.MediaKind);

        // NVMe sem resposta de seek penalty continua NVMe pelo barramento.
        var nvmeNoSeek = MakeDisk(1, WinPeStorageBusType.Nvme, seekPenalty: null);
        Assert.Equal(WinPeDiskMediaKind.Nvme, nvmeNoSeek.MediaKind);

        // Conflito: NVMe reportando seek penalty = true -> Unknown.
        var nvmeConflict = MakeDisk(2, WinPeStorageBusType.Nvme, seekPenalty: true);
        Assert.Equal(WinPeDiskMediaKind.Unknown, nvmeConflict.MediaKind);

        // SATA SSD x HD pelo seek penalty; SATA/SAS/RAID sem resposta = Unknown.
        Assert.Equal(WinPeDiskMediaKind.SataSsd, MakeDisk(3, WinPeStorageBusType.Sata, seekPenalty: false).MediaKind);
        Assert.Equal(WinPeDiskMediaKind.Hdd, MakeDisk(4, WinPeStorageBusType.Sata, seekPenalty: true).MediaKind);
        Assert.Equal(WinPeDiskMediaKind.Unknown, MakeDisk(5, WinPeStorageBusType.Sata, seekPenalty: null).MediaKind);
        Assert.Equal(WinPeDiskMediaKind.Unknown, MakeDisk(6, WinPeStorageBusType.Sas, seekPenalty: null, serial: null).MediaKind);
        Assert.Equal(WinPeDiskMediaKind.Unknown, MakeDisk(7, WinPeStorageBusType.Raid, seekPenalty: null).MediaKind);
    }

    [Fact]
    public void ProtectsUsbSdMmcRemovableVirtualIscsiReadOnlyOfflineMediaImageFfuAndMultiDisk()
    {
        var internalNvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 512, serial: "NVME-000");
        // Pendrive real: bus 7, removível, sem seek penalty.
        var usbPendrive = MakeDisk(1, WinPeStorageBusType.Usb, seekPenalty: null, sizeGb: 32, removable: true, volumeRoots: ["D:\\"]);
        // Case USB-SSD com RemovableMedia = false.
        var usbFixedCase = MakeDisk(2, WinPeStorageBusType.Usb, seekPenalty: false, sizeGb: 256, removable: false);
        var sdCard = MakeDisk(3, WinPeStorageBusType.Sd, seekPenalty: null, sizeGb: 64, removable: true);
        var mmcCard = MakeDisk(4, WinPeStorageBusType.Mmc, seekPenalty: null, sizeGb: 64, removable: false);
        var vhdMounted = MakeDisk(5, WinPeStorageBusType.FileBackedVirtual, seekPenalty: null, sizeGb: 100);
        var iscsiDisk = MakeDisk(6, WinPeStorageBusType.Iscsi, seekPenalty: null, sizeGb: 500);
        var readOnlyDisk = MakeDisk(7, WinPeStorageBusType.Sata, seekPenalty: false, sizeGb: 250, readOnly: true);
        var offlineDisk = MakeDisk(8, WinPeStorageBusType.Sata, seekPenalty: false, sizeGb: 250, offline: true);
        var configMediaDisk = MakeDisk(9, WinPeStorageBusType.Sata, seekPenalty: false, sizeGb: 120, volumeRoots: ["E:\\"]);
        var localImageDisk = MakeDisk(10, WinPeStorageBusType.Sata, seekPenalty: false, sizeGb: 250, volumeRoots: ["F:\\"]);
        var ffuDestDisk = MakeDisk(11, WinPeStorageBusType.Sata, seekPenalty: true, sizeGb: 1000, volumeRoots: ["G:\\"]);
        var spanDiskA = MakeDisk(12, WinPeStorageBusType.Sata, seekPenalty: true, sizeGb: 1000, volumeRoots: ["H:\\"]);
        var spanDiskB = MakeDisk(13, WinPeStorageBusType.Sata, seekPenalty: true, sizeGb: 1000, volumeRoots: ["H:\\"]);

        var snapshot = MakeSnapshot(
            disks:
            [
                internalNvme, usbPendrive, usbFixedCase, sdCard, mmcCard, vhdMounted, iscsiDisk,
                readOnlyDisk, offlineDisk, configMediaDisk, localImageDisk, ffuDestDisk, spanDiskA, spanDiskB,
            ],
            volumes:
            [
                new WinPeVolumeInfo("D:\\", [1]),
                new WinPeVolumeInfo("E:\\", [9]),
                new WinPeVolumeInfo("F:\\", [10]),
                new WinPeVolumeInfo("G:\\", [11]),
                new WinPeVolumeInfo("H:\\", [12, 13]),
            ],
            bootRamdiskSourceDrive: "D:\\");

        var context = new WinPeDiskSelectionContext(
            ConfigMediaRoot: "E:\\",
            LocalImageSourceRoot: "F:\\",
            FfuDestinationRoot: "G:\\");

        var config = new WinPeDiskConfig { WipeScope = WinPeWipeScope.AllInternal };
        var result = WinPeDiskSelector.Select(snapshot, config, context);

        Assert.True(result.IsSuccess, result.Message);
        var plan = result.Value!;
        Assert.Equal(0, plan.OsDisk.DiskNumber);
        Assert.Single(plan.DisksToWipe);
        Assert.Equal(13, plan.ProtectedDisks.Count);

        AssertHasReason(plan, 1, WinPeDiskProtectionReason.UsbBus);
        AssertHasReason(plan, 1, WinPeDiskProtectionReason.RemovableMedia);
        AssertHasReason(plan, 1, WinPeDiskProtectionReason.BootRamdiskSource);
        AssertHasReason(plan, 2, WinPeDiskProtectionReason.UsbBus);
        AssertHasReason(plan, 3, WinPeDiskProtectionReason.SdBus);
        AssertHasReason(plan, 4, WinPeDiskProtectionReason.MmcBus);
        AssertHasReason(plan, 5, WinPeDiskProtectionReason.FileBackedVirtualBus);
        AssertHasReason(plan, 6, WinPeDiskProtectionReason.IscsiBus);
        AssertHasReason(plan, 7, WinPeDiskProtectionReason.ReadOnly);
        AssertHasReason(plan, 8, WinPeDiskProtectionReason.Offline);
        AssertHasReason(plan, 9, WinPeDiskProtectionReason.ConfigMedia);
        AssertHasReason(plan, 10, WinPeDiskProtectionReason.LocalImageSource);
        AssertHasReason(plan, 11, WinPeDiskProtectionReason.FfuDestination);
        AssertHasReason(plan, 12, WinPeDiskProtectionReason.MultiDiskVolume);
        AssertHasReason(plan, 13, WinPeDiskProtectionReason.MultiDiskVolume);
    }

    [Fact]
    public void PrefersNvmeThenSataSsdThenHddAndAppliesWipeScopeRules()
    {
        var nvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 256);
        var sataSsd = MakeDisk(1, WinPeStorageBusType.Sata, seekPenalty: false, sizeGb: 512);
        var hdd = MakeDisk(2, WinPeStorageBusType.Sata, seekPenalty: true, sizeGb: 2000);
        var snapshot = MakeSnapshot([nvme, sataSsd, hdd]);

        // Padrão: OsDiskOnly -> só NVMe.
        var osOnly = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig(), DefaultIsoContext);
        Assert.True(osOnly.IsSuccess, osOnly.Message);
        Assert.Equal(0, osOnly.Value!.OsDisk.DiskNumber);
        Assert.Equal([0], osOnly.Value.DisksToWipe.Select(d => d.DiskNumber));
        Assert.Equal([1, 2], osOnly.Value.UntouchedDisks.Select(d => d.DiskNumber));

        // AllSsd -> NVMe + SATA SSD (HD intacto).
        var allSsd = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig { WipeScope = WinPeWipeScope.AllSsd }, DefaultIsoContext);
        Assert.True(allSsd.IsSuccess, allSsd.Message);
        Assert.Equal([0, 1], allSsd.Value!.DisksToWipe.Select(d => d.DiskNumber));
        Assert.Equal([2], allSsd.Value.UntouchedDisks.Select(d => d.DiskNumber));

        // AllHdd com OsDisk=Nvme -> disco do Windows sempre entra + todos os HDs (SATA SSD intacto).
        var allHdd = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig { WipeScope = WinPeWipeScope.AllHdd }, DefaultIsoContext);
        Assert.True(allHdd.IsSuccess, allHdd.Message);
        Assert.Equal([0, 2], allHdd.Value!.DisksToWipe.Select(d => d.DiskNumber));
        Assert.Equal([1], allHdd.Value.UntouchedDisks.Select(d => d.DiskNumber));

        // AllInternal -> todos os 3.
        var allInternal = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig { WipeScope = WinPeWipeScope.AllInternal }, DefaultIsoContext);
        Assert.True(allInternal.IsSuccess, allInternal.Message);
        Assert.Equal([0, 1, 2], allInternal.Value!.DisksToWipe.Select(d => d.DiskNumber));
        Assert.Empty(allInternal.Value.UntouchedDisks);

        // OsDisk=Hdd + WipeScope=AllSsd -> HD (SO) + NVMe + SATA SSD.
        var hddOsWithAllSsd = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            OsDisk = WinPeOsDiskPolicy.Hdd,
            WipeScope = WinPeWipeScope.AllSsd,
        }, DefaultIsoContext);
        Assert.True(hddOsWithAllSsd.IsSuccess, hddOsWithAllSsd.Message);
        Assert.Equal(2, hddOsWithAllSsd.Value!.OsDisk.DiskNumber);
        Assert.Equal([2, 0, 1], hddOsWithAllSsd.Value.DisksToWipe.Select(d => d.DiskNumber));
    }

    [Fact]
    public void TieBreakerAbortsByDefaultResolvesLargestSmallestAndAbortsOnExactSizeTie()
    {
        var smallNvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 256);
        var bigNvme = MakeDisk(1, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 1000);
        var snapshot = MakeSnapshot([smallNvme, bigNvme]);

        var abort = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            OsDiskTieBreaker = WinPeOsDiskTieBreaker.AbortIfMultiple,
        }, DefaultIsoContext);
        Assert.False(abort.IsSuccess);

        var largest = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            OsDiskTieBreaker = WinPeOsDiskTieBreaker.Largest,
        }, DefaultIsoContext);
        Assert.True(largest.IsSuccess, largest.Message);
        Assert.Equal(1, largest.Value!.OsDisk.DiskNumber);

        var smallest = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            OsDiskTieBreaker = WinPeOsDiskTieBreaker.Smallest,
        }, DefaultIsoContext);
        Assert.True(smallest.IsSuccess, smallest.Message);
        Assert.Equal(0, smallest.Value!.OsDisk.DiskNumber);

        // Empate exato de tamanho sempre aborta, mesmo com Largest/Smallest.
        var equalSnapshot = MakeSnapshot([
            MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 500),
            MakeDisk(1, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 500),
        ]);
        Assert.False(WinPeDiskSelector.Select(equalSnapshot, new WinPeDiskConfig { OsDiskTieBreaker = WinPeOsDiskTieBreaker.Largest }, DefaultIsoContext).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(equalSnapshot, new WinPeDiskConfig { OsDiskTieBreaker = WinPeOsDiskTieBreaker.Smallest }, DefaultIsoContext).IsSuccess);
    }

    [Fact]
    public void HyperVUnknownMediaTypeRequiresAllowUnknownAndNeverCountsForAllSsdOrAllHdd()
    {
        // Referência real: disco Hyper-V = bus 10 (SAS), sem seek penalty e sem serial; ISO em CD-ROM (PEBootRamdiskSourceDrive vazio).
        var hyperVDisk = MakeDisk(0, WinPeStorageBusType.Sas, seekPenalty: null, sizeGb: 127, model: "Msft Virtual Disk", serial: null);
        var snapshot = MakeSnapshot(
            disks: [hyperVDisk],
            volumes: [new WinPeVolumeInfo("D:\\", [])],
            bootRamdiskSourceDrive: null);
        var context = new WinPeDiskSelectionContext(ConfigMediaRoot: "D:\\");

        // Sem allowUnknownMediaType -> aborta.
        var blocked = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig { AllowUnknownMediaType = false }, context);
        Assert.False(blocked.IsSuccess);

        // Com allowUnknownMediaType = true e OsDiskOnly -> aceita.
        var allowed = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig { AllowUnknownMediaType = true }, context);
        Assert.True(allowed.IsSuccess, allowed.Message);
        Assert.Equal(0, allowed.Value!.OsDisk.DiskNumber);

        // Com allowUnknownMediaType = true e AllInternal -> aceita.
        var allInternal = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            WipeScope = WinPeWipeScope.AllInternal,
        }, context);
        Assert.True(allInternal.IsSuccess, allInternal.Message);

        // Nunca conta como SSD ou HD para AllSsd / AllHdd -> aborta mesmo com allowUnknownMediaType = true.
        Assert.False(WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            WipeScope = WinPeWipeScope.AllSsd,
        }, context).IsSuccess);

        Assert.False(WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            WipeScope = WinPeWipeScope.AllHdd,
        }, context).IsSuccess);

        // Também aborta se o usuário pediu explicitamente SataSsd, Hdd ou Nvme.
        Assert.False(WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            OsDisk = WinPeOsDiskPolicy.SataSsd,
        }, context).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            OsDisk = WinPeOsDiskPolicy.Hdd,
        }, context).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig
        {
            AllowUnknownMediaType = true,
            OsDisk = WinPeOsDiskPolicy.Nvme,
        }, context).IsSuccess);
    }

    [Fact]
    public void ProbeErrorOnNonRemovableDiskAbortsButRemovableErrorOnlyProtects()
    {
        var healthyNvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 500);
        var brokenInternal = MakeDisk(1, WinPeStorageBusType.Sata, seekPenalty: null, sizeGb: 0, probeError: "IOCTL falhou (Win32 5)");
        var brokenUsb = MakeDisk(2, WinPeStorageBusType.Usb, seekPenalty: null, sizeGb: 0, removable: true, probeError: "ERROR_NOT_READY");

        var withBrokenInternal = MakeSnapshot([healthyNvme, brokenInternal]);
        Assert.False(WinPeDiskSelector.Select(withBrokenInternal, new WinPeDiskConfig(), DefaultIsoContext).IsSuccess);

        // Disco com erro de abertura antes de identificar barramento (Unknown, Removable=false) -> aborta.
        var unopenableDisk = MakeDisk(3, WinPeStorageBusType.Unknown, seekPenalty: null, sizeGb: 0, removable: false, probeError: "CreateFile falhou");
        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([healthyNvme, unopenableDisk]), new WinPeDiskConfig(), DefaultIsoContext).IsSuccess);

        // Erro apenas no USB removível não impede seleção do NVMe interno.
        var withBrokenUsb = MakeSnapshot([healthyNvme, brokenUsb]);
        var ok = WinPeDiskSelector.Select(withBrokenUsb, new WinPeDiskConfig(), DefaultIsoContext);
        Assert.True(ok.IsSuccess, ok.Message);
        Assert.Equal(0, ok.Value!.OsDisk.DiskNumber);
        AssertHasReason(ok.Value, 2, WinPeDiskProtectionReason.UsbBus);

        // Erro ao sondar extents de um volume aborta.
        var badVolumeSnapshot = MakeSnapshot(
            [healthyNvme],
            volumes: [DefaultIsoMediaVolume, new WinPeVolumeInfo("C:\\", [], "IOCTL falhou")]);
        Assert.False(WinPeDiskSelector.Select(badVolumeSnapshot, new WinPeDiskConfig(), DefaultIsoContext).IsSuccess);
    }

    [Fact]
    public void EnforcesMinimumSizeRequireEmptyDiskAndFirmwareLayoutCompatibility()
    {
        var smallDisk = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 50);
        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([smallDisk]), new WinPeDiskConfig { MinimumOsDiskGb = 64 }, DefaultIsoContext).IsSuccess);

        var partitionedDisk = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 256, partitions: 2);
        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([partitionedDisk]), new WinPeDiskConfig { RequireEmptyDisk = true }, DefaultIsoContext).IsSuccess);

        var emptyDisk = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 256, partitions: 0);
        Assert.True(WinPeDiskSelector.Select(MakeSnapshot([emptyDisk]), new WinPeDiskConfig { RequireEmptyDisk = true }, DefaultIsoContext).IsSuccess);

        // Firmware x layout.
        var uefiAuto = WinPeDiskSelector.Select(MakeSnapshot([emptyDisk], firmware: WinPeFirmwareType.Uefi), new WinPeDiskConfig { Layout = WinPePartitionLayout.Automatic }, DefaultIsoContext);
        Assert.True(uefiAuto.IsSuccess);
        Assert.Equal(WinPePartitionLayout.Gpt, uefiAuto.Value!.ResolvedLayout);

        var biosAuto = WinPeDiskSelector.Select(MakeSnapshot([emptyDisk], firmware: WinPeFirmwareType.Bios), new WinPeDiskConfig { Layout = WinPePartitionLayout.Automatic }, DefaultIsoContext);
        Assert.True(biosAuto.IsSuccess);
        Assert.Equal(WinPePartitionLayout.Mbr, biosAuto.Value!.ResolvedLayout);

        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([emptyDisk], firmware: WinPeFirmwareType.Unknown), new WinPeDiskConfig { Layout = WinPePartitionLayout.Automatic }, DefaultIsoContext).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([emptyDisk], firmware: WinPeFirmwareType.Uefi), new WinPeDiskConfig { Layout = WinPePartitionLayout.Mbr }, DefaultIsoContext).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(MakeSnapshot([emptyDisk], firmware: WinPeFirmwareType.Bios), new WinPeDiskConfig { Layout = WinPePartitionLayout.Gpt }, DefaultIsoContext).IsSuccess);
    }

    [Fact]
    public void RevalidateTargetsMatchesExactIdentityAndAbortsOnAnyChange()
    {
        var nvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 512, model: "Samsung 990 PRO", serial: "S73WNJ0W123456");
        var hyperV = MakeDisk(1, WinPeStorageBusType.Sas, seekPenalty: null, sizeGb: 127, model: "Msft Virtual Disk", serial: null);
        var plan = WinPeDiskSelector.Select(
            MakeSnapshot([nvme, hyperV]),
            new WinPeDiskConfig { AllowUnknownMediaType = true, WipeScope = WinPeWipeScope.AllInternal },
            DefaultIsoContext).Value!;

        // Mesmo número, serial, modelo e tamanho (incluindo Hyper-V sem serial).
        Assert.True(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([nvme, hyperV])).IsSuccess);

        // Número mudou.
        var renumbered = nvme with { DiskNumber = 2 };
        Assert.False(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([renumbered, hyperV])).IsSuccess);

        // Serial mudou.
        var differentSerial = nvme with { SerialNumber = "OUTRO-SERIAL" };
        Assert.False(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([differentSerial, hyperV])).IsSuccess);

        // Modelo mudou.
        var differentModel = nvme with { Model = "Outro Modelo" };
        Assert.False(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([differentModel, hyperV])).IsSuccess);

        // Tamanho mudou.
        var differentSize = nvme with { SizeBytes = nvme.SizeBytes + 4096 };
        Assert.False(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([differentSize, hyperV])).IsSuccess);

        // Estado mudou para somente leitura.
        var nowReadOnly = nvme with { IsReadOnly = true };
        Assert.False(WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([nowReadOnly, hyperV])).IsSuccess);

        // Barramento mudou para qualquer tipo fora da lista de permissão -> aborta.
        WinPeStorageBusType[] disallowedBuses =
        [
            WinPeStorageBusType.Unknown,
            WinPeStorageBusType.Ieee1394,
            WinPeStorageBusType.Fibre,
            WinPeStorageBusType.Ssa,
            WinPeStorageBusType.Spaces,
            WinPeStorageBusType.NvmeOf,
            WinPeStorageBusType.Scm,
            WinPeStorageBusType.Ufs,
            WinPeStorageBusType.Atapi,
            WinPeStorageBusType.Virtual,
            WinPeStorageBusType.FileBackedVirtual,
            WinPeStorageBusType.Iscsi,
            WinPeStorageBusType.Usb,
            (WinPeStorageBusType)99,
        ];
        foreach (var bus in disallowedBuses)
        {
            var mutated = nvme with { BusType = bus };
            Assert.False(
                WinPeDiskSelector.RevalidateTargets(plan.ExpectedTargets, MakeSnapshot([mutated, hyperV])).IsSuccess,
                $"RevalidateTargets deveria abortar para barramento '{bus}'.");
        }
    }

    [Fact]
    public void BusAllowlistPermitsOnlyInternalBusesProtectsAllOthersAndAbortsNonRemovableUnknown()
    {
        var eligibleBuses = new[]
        {
            WinPeStorageBusType.Nvme,
            WinPeStorageBusType.Sata,
            WinPeStorageBusType.Ata,
            WinPeStorageBusType.Scsi,
            WinPeStorageBusType.Sas,
            WinPeStorageBusType.Raid,
        };

        foreach (var bus in eligibleBuses)
        {
            var disk = MakeDisk(0, bus, seekPenalty: false, sizeGb: 256);
            var res = WinPeDiskSelector.Select(MakeSnapshot([disk]), new WinPeDiskConfig(), DefaultIsoContext);
            Assert.True(res.IsSuccess, $"Barramento '{bus}' deveria ser elegível: {res.Message}");
            Assert.Equal(0, res.Value!.OsDisk.DiskNumber);
        }

        // Qualquer outro barramento (incluindo valor não definido no enum) é protegido.
        var nvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 512);
        var protectedBuses = new[]
        {
            WinPeStorageBusType.Ieee1394,
            WinPeStorageBusType.Fibre,
            WinPeStorageBusType.Ssa,
            WinPeStorageBusType.Spaces,
            WinPeStorageBusType.NvmeOf,
            WinPeStorageBusType.Scm,
            WinPeStorageBusType.Ufs,
            WinPeStorageBusType.Atapi,
            WinPeStorageBusType.Virtual,
            (WinPeStorageBusType)99,
        };

        var disks = new List<WinPeDiskInfo> { nvme };
        for (var i = 0; i < protectedBuses.Length; i++)
            disks.Add(MakeDisk(i + 1, protectedBuses[i], seekPenalty: false, sizeGb: 512));

        var allowAll = new WinPeDiskConfig { WipeScope = WinPeWipeScope.AllInternal, AllowUnknownMediaType = true };
        var result = WinPeDiskSelector.Select(MakeSnapshot(disks), allowAll, DefaultIsoContext);
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal([0], result.Value!.DisksToWipe.Select(d => d.DiskNumber));
        Assert.Equal(protectedBuses.Length, result.Value.ProtectedDisks.Count);

        for (var i = 0; i < protectedBuses.Length; i++)
        {
            var expectedReason = protectedBuses[i] == WinPeStorageBusType.Virtual
                ? WinPeDiskProtectionReason.VirtualBus
                : WinPeDiskProtectionReason.UnsupportedBus;
            AssertHasReason(result.Value, i + 1, expectedReason);
        }

        // Disco não removível com barramento Unknown -> aborta a seleção (mesmo com allowUnknownMediaType = true).
        var unknownFixed = MakeDisk(20, WinPeStorageBusType.Unknown, seekPenalty: false, sizeGb: 512, removable: false);
        var aborted = WinPeDiskSelector.Select(MakeSnapshot([nvme, unknownFixed]), allowAll, DefaultIsoContext);
        Assert.False(aborted.IsSuccess);

        // Disco removível com barramento Unknown -> protegido sem abortar.
        var unknownRemovable = MakeDisk(21, WinPeStorageBusType.Unknown, seekPenalty: null, sizeGb: 32, removable: true);
        var withRemovableUnknown = WinPeDiskSelector.Select(MakeSnapshot([nvme, unknownRemovable]), allowAll, DefaultIsoContext);
        Assert.True(withRemovableUnknown.IsSuccess, withRemovableUnknown.Message);
        AssertHasReason(withRemovableUnknown.Value!, 21, WinPeDiskProtectionReason.UnsupportedBus);
        AssertHasReason(withRemovableUnknown.Value!, 21, WinPeDiskProtectionReason.RemovableMedia);
    }

    [Fact]
    public void ClassifyMediaKindAlwaysReturnsUnknownOutsideBusAllowlist()
    {
        WinPeStorageBusType[] disallowedBuses =
        [
            WinPeStorageBusType.Unknown,
            WinPeStorageBusType.Atapi,
            WinPeStorageBusType.Ieee1394,
            WinPeStorageBusType.Ssa,
            WinPeStorageBusType.Fibre,
            WinPeStorageBusType.Usb,
            WinPeStorageBusType.Iscsi,
            WinPeStorageBusType.Sd,
            WinPeStorageBusType.Mmc,
            WinPeStorageBusType.Virtual,
            WinPeStorageBusType.FileBackedVirtual,
            WinPeStorageBusType.Spaces,
            WinPeStorageBusType.Scm,
            WinPeStorageBusType.Ufs,
            WinPeStorageBusType.NvmeOf,
            (WinPeStorageBusType)99,
        ];

        foreach (var bus in disallowedBuses)
        {
            Assert.Equal(WinPeDiskMediaKind.Unknown, WinPeDiskInfo.ClassifyMediaKind(bus, false));
            Assert.Equal(WinPeDiskMediaKind.Unknown, WinPeDiskInfo.ClassifyMediaKind(bus, true));
            Assert.Equal(WinPeDiskMediaKind.Unknown, WinPeDiskInfo.ClassifyMediaKind(bus, null));
        }

        // Dentro da lista de permissão (não-NVMe), seek penalty define SSD vs HD.
        foreach (var bus in new[] { WinPeStorageBusType.Sata, WinPeStorageBusType.Ata, WinPeStorageBusType.Scsi, WinPeStorageBusType.Sas, WinPeStorageBusType.Raid })
        {
            Assert.Equal(WinPeDiskMediaKind.SataSsd, WinPeDiskInfo.ClassifyMediaKind(bus, false));
            Assert.Equal(WinPeDiskMediaKind.Hdd, WinPeDiskInfo.ClassifyMediaKind(bus, true));
            Assert.Equal(WinPeDiskMediaKind.Unknown, WinPeDiskInfo.ClassifyMediaKind(bus, null));
        }
    }

    [Fact]
    public void RequiresConfigMediaRootAndValidatesAllSpecialVolumePathsAgainstProbedVolumes()
    {
        var nvme = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, sizeGb: 512);
        var isoVolume = new WinPeVolumeInfo("E:\\", []);
        var snapshot = MakeSnapshot([nvme], volumes: [isoVolume]);
        var config = new WinPeDiskConfig();

        // ConfigMediaRoot ausente / vazio / nulo -> aborta.
        Assert.False(WinPeDiskSelector.Select(snapshot, config, context: null).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "   ")).IsSuccess);

        // ConfigMediaRoot inválido, X:\, UNC ou não presente nos volumes sondados -> aborta.
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "invalido")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:relativo")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "X:\\")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: @"\\srv\share")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "Z:\\")).IsSuccess);

        // Volume de CD/ISO sondado com zero discos é válido para ConfigMediaRoot e LocalImageSourceRoot.
        var okIso = WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(
            ConfigMediaRoot: "E:\\",
            LocalImageSourceRoot: "E:\\sources\\install.esd"));
        Assert.True(okIso.IsSuccess, okIso.Message);

        // LocalImageSourceRoot inválido, X:\ ou fora dos volumes sondados -> aborta.
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", LocalImageSourceRoot: "invalido")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", LocalImageSourceRoot: "X:\\")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", LocalImageSourceRoot: "Z:\\")).IsSuccess);

        // FfuDestinationRoot: UNC válido é aceito; caminho inválido, X:\ ou volume não sondado -> aborta.
        var okUncFfu = WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(
            ConfigMediaRoot: "E:\\",
            FfuDestinationRoot: @"\\servidor\backups\winpe"));
        Assert.True(okUncFfu.IsSuccess, okUncFfu.Message);

        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", FfuDestinationRoot: "invalido")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", FfuDestinationRoot: "X:\\")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", FfuDestinationRoot: "Z:\\")).IsSuccess);
        Assert.False(WinPeDiskSelector.Select(snapshot, config, new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\", FfuDestinationRoot: @"\\.\PhysicalDrive0")).IsSuccess);

        // BootRamdiskSourceDrive: X:\ é aceito; volume sondado (inclusive CD/ISO com 0 discos) é aceito; inválido ou não sondado -> aborta.
        Assert.True(WinPeDiskSelector.Select(
            MakeSnapshot([nvme], volumes: [isoVolume], bootRamdiskSourceDrive: "X:\\"),
            config,
            new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\")).IsSuccess);

        Assert.True(WinPeDiskSelector.Select(
            MakeSnapshot([nvme], volumes: [isoVolume], bootRamdiskSourceDrive: "E:\\"),
            config,
            new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\")).IsSuccess);

        Assert.False(WinPeDiskSelector.Select(
            MakeSnapshot([nvme], volumes: [isoVolume], bootRamdiskSourceDrive: "invalido"),
            config,
            new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\")).IsSuccess);

        Assert.False(WinPeDiskSelector.Select(
            MakeSnapshot([nvme], volumes: [isoVolume], bootRamdiskSourceDrive: "Z:\\"),
            config,
            new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\")).IsSuccess);
    }

    [Fact]
    public void MediaLocatorFindsSingleMediaByMediaIdAndRejectsZeroOrDuplicates()
    {
        var mediaId = Guid.Parse("22222222-3333-4444-5555-666666666666");
        var otherMediaId = Guid.Parse("99999999-8888-7777-6666-555555555555");

        var targetConfigJson = WinPeConfigSerializer.SerializeConfig(new WinPeAutonomousConfig { MediaId = mediaId });
        var otherConfigJson = WinPeConfigSerializer.SerializeConfig(new WinPeAutonomousConfig { MediaId = otherMediaId });

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"X:\WinProvision\WinPE\winpe-config.json"] = targetConfigJson, // X: deve ser ignorado
            [@"D:\WinProvision\WinPE\winpe-config.json"] = otherConfigJson,
            [@"E:\WinProvision\WinPE\winpe-config.json"] = targetConfigJson,
        };

        var found = WinPeMediaLocator.LocateByMediaId(
            ["X:\\", "C:\\", "D:\\", "E:\\"],
            mediaId,
            path => files.GetValueOrDefault(path));

        Assert.True(found.IsSuccess, found.Message);
        Assert.Equal("E:\\", found.Value!.RootPath);

        // Nenhuma mídia encontrada -> aborta.
        var notFound = WinPeMediaLocator.LocateByMediaId(["C:\\", "D:\\"], mediaId, path => files.GetValueOrDefault(path));
        Assert.False(notFound.IsSuccess);

        // Duas mídias com o mesmo mediaId -> aborta.
        files[@"F:\WinProvision\WinPE\winpe-config.json"] = targetConfigJson;
        var duplicate = WinPeMediaLocator.LocateByMediaId(["D:\\", "E:\\", "F:\\"], mediaId, path => files.GetValueOrDefault(path));
        Assert.False(duplicate.IsSuccess);
    }

    [Fact]
    public void RepeatInstallGuardBlocksMatchingMediaIdAllowsDifferentAndBlocksCorruptedStamp()
    {
        var mediaId = Guid.Parse("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");
        var otherMediaId = Guid.Parse("cccccccc-4444-5555-6666-dddddddddddd");
        var osDisk = MakeDisk(0, WinPeStorageBusType.Nvme, seekPenalty: false, volumeRoots: ["C:\\"], serial: "SN-01");

        var stamp = WinPeRepeatInstallGuard.CreateStamp(mediaId, osDisk, new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero));
        var stampJson = WinPeConfigSerializer.SerializeMediaStamp(stamp);
        var roundTrip = WinPeConfigSerializer.DeserializeMediaStamp(stampJson);
        Assert.True(roundTrip.IsSuccess, roundTrip.Message);
        Assert.Equal(mediaId, roundTrip.Value!.MediaId);
        Assert.Equal(0, roundTrip.Value.DiskNumber);
        Assert.Equal("SN-01", roundTrip.Value.DiskSerialNumber);

        var stampPath = @"C:\Windows\Panther\winprovision-media-stamp.json";

        // Mesmo mediaId -> bloqueia.
        var blocked = WinPeRepeatInstallGuard.CheckDisk(
            osDisk,
            mediaId,
            blockRepeatInstall: true,
            path => string.Equals(path, stampPath, StringComparison.OrdinalIgnoreCase) ? stampJson : null);
        Assert.True(blocked.IsSuccess);
        Assert.True(blocked.Value!.IsBlocked);
        Assert.Equal(stampPath, blocked.Value.MatchedStampPath);

        // Outro mediaId -> permite.
        var allowedOther = WinPeRepeatInstallGuard.CheckDisk(
            osDisk,
            otherMediaId,
            blockRepeatInstall: true,
            path => string.Equals(path, stampPath, StringComparison.OrdinalIgnoreCase) ? stampJson : null);
        Assert.True(allowedOther.IsSuccess);
        Assert.False(allowedOther.Value!.IsBlocked);

        // Sem marcador -> permite.
        var allowedEmpty = WinPeRepeatInstallGuard.CheckDisk(osDisk, mediaId, blockRepeatInstall: true, _ => null);
        Assert.True(allowedEmpty.IsSuccess);
        Assert.False(allowedEmpty.Value!.IsBlocked);

        // Bloqueio desligado -> permite mesmo com mediaId igual.
        var disabled = WinPeRepeatInstallGuard.CheckDisk(osDisk, mediaId, blockRepeatInstall: false, _ => stampJson);
        Assert.True(disabled.IsSuccess);
        Assert.False(disabled.Value!.IsBlocked);

        // Marcador corrompido -> bloqueia por segurança.
        var corrupted = WinPeRepeatInstallGuard.CheckDisk(
            osDisk,
            mediaId,
            blockRepeatInstall: true,
            path => string.Equals(path, stampPath, StringComparison.OrdinalIgnoreCase) ? "{ invalido" : null);
        Assert.True(corrupted.IsSuccess);
        Assert.True(corrupted.Value!.IsBlocked);
    }

    [Fact]
    public void Win32StorageParsersDecodeSyntheticIoctlBuffersAccurately()
    {
        // 1. STORAGE_DEVICE_DESCRIPTOR: NVMe (bus 17), não removível, modelo e serial.
        var nvmeDesc = BuildStorageDeviceDescriptor(busType: 17, removable: false, vendor: "Samsung", product: "SSD 990 PRO", serial: "S73WNJ0W");
        Assert.True(Win32StorageParsers.TryParseStorageDeviceDescriptor(nvmeDesc, out var parsedNvme));
        Assert.Equal(WinPeStorageBusType.Nvme, parsedNvme.BusType);
        Assert.False(parsedNvme.IsRemovableMedia);
        Assert.Equal("Samsung SSD 990 PRO", parsedNvme.Model);
        Assert.Equal("S73WNJ0W", parsedNvme.SerialNumber);

        // Hyper-V (bus 10, sem serial).
        var hvDesc = BuildStorageDeviceDescriptor(busType: 10, removable: false, vendor: "Msft", product: "Virtual Disk", serial: null);
        Assert.True(Win32StorageParsers.TryParseStorageDeviceDescriptor(hvDesc, out var parsedHv));
        Assert.Equal(WinPeStorageBusType.Sas, parsedHv.BusType);
        Assert.Null(parsedHv.SerialNumber);

        // 2. DEVICE_SEEK_PENALTY_DESCRIPTOR.
        var seekZero = new byte[12];
        seekZero[8] = 0;
        Assert.True(Win32StorageParsers.TryParseSeekPenalty(seekZero, out var penaltyFalse));
        Assert.False(penaltyFalse);

        seekZero[8] = 1;
        Assert.True(Win32StorageParsers.TryParseSeekPenalty(seekZero, out var penaltyTrue));
        Assert.True(penaltyTrue);

        // 3. DISK_GEOMETRY_EX.
        var geom = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(geom.AsSpan(20, 4), 4096);
        BinaryPrimitives.WriteInt64LittleEndian(geom.AsSpan(24, 8), 512L * GiB);
        Assert.True(Win32StorageParsers.TryParseDriveGeometryEx(geom, out var parsedSize, out var parsedSector));
        Assert.Equal(512L * GiB, parsedSize);
        Assert.Equal(4096, parsedSector);

        // 4. DRIVE_LAYOUT_INFORMATION_EX: MBR vazio com 4 slots zerados deve contar 0 partições.
        var emptyMbr = new byte[48 + (4 * 144)];
        BinaryPrimitives.WriteUInt32LittleEndian(emptyMbr.AsSpan(0, 4), 0); // MBR
        BinaryPrimitives.WriteUInt32LittleEndian(emptyMbr.AsSpan(4, 4), 4); // 4 slots vazios
        Assert.True(Win32StorageParsers.TryParseDriveLayoutEx(emptyMbr, out var mbrLayout));
        Assert.Equal(WinPeDiskPartitionStyle.Mbr, mbrLayout.PartitionStyle);
        Assert.Equal(0, mbrLayout.PartitionCount);

        // 5. GET_DISK_ATTRIBUTES (offline + read-only).
        var attrs = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(attrs.AsSpan(8, 8), 0x3UL);
        Assert.True(Win32StorageParsers.TryParseDiskAttributes(attrs, out var parsedAttrs));
        Assert.True(parsedAttrs.IsOffline);
        Assert.True(parsedAttrs.IsReadOnly);

        // 6. VOLUME_DISK_EXTENTS multi-disco (discos 2 e 0).
        var extents = new byte[8 + (2 * 24)];
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(0, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(8, 4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(extents.AsSpan(32, 4), 0);
        Assert.True(Win32StorageParsers.TryParseVolumeDiskExtents(extents, out var diskNumbers));
        Assert.Equal([0, 2], diskNumbers);

        // 7. QueryDosDeviceW PhysicalDriveN parsing.
        var dosDevices = "C:\0PhysicalDrive2\0PhysicalDrive0\0HarddiskVolume1\0PhysicalDriveX\0\0";
        Assert.Equal([0, 2], Win32StorageParsers.ParsePhysicalDriveNumbers(dosDevices));
    }

    private static void AssertHasReason(WinPeDiskSelectionPlan plan, int diskNumber, WinPeDiskProtectionReason reason)
    {
        var entry = Assert.Single(plan.ProtectedDisks, p => p.Disk.DiskNumber == diskNumber);
        Assert.Contains(reason, entry.Reasons);
        Assert.False(string.IsNullOrWhiteSpace(entry.Summary));
    }

    private static byte[] BuildStorageDeviceDescriptor(
        int busType,
        bool removable,
        string? vendor,
        string? product,
        string? serial)
    {
        var buffer = new byte[256];
        var cursor = 40;

        uint WriteString(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            var start = (uint)cursor;
            var bytes = Encoding.ASCII.GetBytes(text);
            bytes.CopyTo(buffer, cursor);
            cursor += bytes.Length + 1;
            return start;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), (uint)buffer.Length);
        buffer[10] = removable ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), WriteString(vendor));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), WriteString(product));
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(24, 4), WriteString(serial));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28, 4), busType);
        return buffer;
    }
}
