using System.Buffers.Binary;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPePartitionPlannerTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private const long MiB = WinPePartitionPlanner.BytesPerMiB;
    private static readonly Guid TestMediaId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid PartEfiId = Guid.Parse("00000001-0000-0000-0000-000000000001");
    private static readonly Guid PartMsrId = Guid.Parse("00000002-0000-0000-0000-000000000002");
    private static readonly Guid PartWinId = Guid.Parse("00000003-0000-0000-0000-000000000003");
    private static readonly Guid PartRecId = Guid.Parse("00000004-0000-0000-0000-000000000004");
    private static readonly Guid PartStageId = Guid.Parse("00000005-0000-0000-0000-000000000005");
    private static readonly string ValidSha256 = new('a', 64);

    private static WindowsImage MakeDownloadImage(long sizeMb = 5000) =>
        new(
            FileName: "26100.1742.240906-0331.ge_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_pt-br.esd",
            LanguageCode: "pt-br",
            Architecture: "x64",
            Editions: ["Professional"],
            SizeBytes: sizeMb * MiB,
            Hash: ValidSha256,
            Source: new Uri("http://dl.delivery.mp.microsoft.com/filestreamingservice/files/test.esd"));

    private static WinPeAutonomousConfig MakeConfig(
        WinPeImageSource source = WinPeImageSource.DownloadEsd,
        WinPeDownloadStrategy strategy = WinPeDownloadStrategy.StageOnTargetDisk,
        bool allowFallbackToWipe = false,
        WinPeWipeScope wipeScope = WinPeWipeScope.OsDiskOnly,
        WinPeRecoveryMode recovery = WinPeRecoveryMode.Partition,
        int countdownSeconds = 30,
        string secondaryLabelPrefix = "Data") =>
        new()
        {
            MediaId = TestMediaId,
            Image = new WinPeImageConfig
            {
                Source = source,
                Download = new WinPeDownloadImageConfig
                {
                    Strategy = strategy,
                    AllowFallbackToWipe = allowFallbackToWipe,
                    DeleteCacheAfterApply = true,
                },
                Local = new WinPeLocalImageConfig
                {
                    EditionId = "Professional",
                },
            },
            Disk = new WinPeDiskConfig
            {
                WipeScope = wipeScope,
                Recovery = recovery,
                RecoveryPartitionMb = 1000,
                SystemPartitionMb = 300,
                SecondaryDataLabelPrefix = secondaryLabelPrefix,
            },
            Safety = new WinPeSafetyConfig
            {
                CountdownSeconds = countdownSeconds,
            },
        };

    private static WinPeDiskInfo MakeDisk(
        int number,
        long sizeGb = 256,
        WinPeStorageBusType bus = WinPeStorageBusType.Nvme,
        bool? seekPenalty = false,
        WinPeDiskPartitionStyle style = WinPeDiskPartitionStyle.Gpt,
        int partitions = 3,
        string? serial = null,
        IReadOnlyList<string>? volumeRoots = null,
        IReadOnlyList<WinPeDiskPartitionEntry>? partitionEntries = null) =>
        new(
            DiskNumber: number,
            Model: $"TestDisk-{number}",
            SerialNumber: serial ?? $"SER-{number}",
            SizeBytes: sizeGb * GiB,
            BusType: bus,
            IsRemovableMedia: false,
            IncursSeekPenalty: seekPenalty,
            TrimEnabled: seekPenalty == false,
            IsReadOnly: false,
            IsOffline: false,
            PartitionStyle: style,
            PartitionCount: partitions,
            VolumeRoots: volumeRoots ?? [],
            ProbeError: null,
            Partitions: partitionEntries);

    private static (WinPeDiskProbeSnapshot Snapshot, WinPeDiskSelectionPlan Plan) SelectSingleOsDisk(
        WinPeDiskInfo osDisk,
        WinPeAutonomousConfig config,
        WinPeFirmwareType firmware = WinPeFirmwareType.Uefi,
        IReadOnlyList<WinPeDiskInfo>? extraDisks = null,
        IReadOnlyList<WinPeVolumeInfo>? extraVolumes = null,
        WinPeDiskSelectionContext? selectionContext = null)
    {
        var disks = new List<WinPeDiskInfo> { osDisk };
        if (extraDisks is not null)
            disks.AddRange(extraDisks);

        var volumes = new List<WinPeVolumeInfo> { new("M:\\", []) };
        if (extraVolumes is not null)
            volumes.AddRange(extraVolumes);

        var snapshot = new WinPeDiskProbeSnapshot(firmware, null, disks, volumes);
        var ctx = selectionContext ?? new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\");
        var selected = WinPeDiskSelector.Select(snapshot, config.Disk, ctx);
        Assert.True(selected.IsSuccess, selected.Message);
        return (snapshot, selected.Value!);
    }

    [Fact]
    public void RejectsLegacyBiosAndMbrWithClearError()
    {
        var config = MakeConfig();
        var osDisk = MakeDisk(0, style: WinPeDiskPartitionStyle.Mbr);
        var (snapshot, diskPlan) = SelectSingleOsDisk(osDisk, config, firmware: WinPeFirmwareType.Bios);

        var result = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: MakeDownloadImage()));

        Assert.False(result.IsSuccess);
        Assert.Contains("UEFI/GPT", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsWhenNetworkNotVerifiedBeforeDownloadOrShrink()
    {
        var config = MakeConfig(WinPeImageSource.DownloadEsd, WinPeDownloadStrategy.StageOnTargetDisk);
        var osDisk = MakeDisk(0, volumeRoots: ["C:\\"]);
        var (snapshot, diskPlan) = SelectSingleOsDisk(
            osDisk,
            config,
            extraVolumes: [new WinPeVolumeInfo("C:\\", [0])]);

        var result = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: false,
                DownloadImage: MakeDownloadImage(),
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartEfiId, 300 * MiB),
                    new WinPeExistingPartitionInfo(PartMsrId, 16 * MiB),
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 40000, AvailableFreeBytes: 60 * GiB),
                ]));

        Assert.False(result.IsSuccess);
        Assert.Contains("rede", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsIfProtectedMediaImageOrFfuDiskAppearsInDiskPlan()
    {
        var config = MakeConfig(WinPeImageSource.LocalMedia);
        var osDisk = MakeDisk(0, volumeRoots: ["F:\\"]);
        var snapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("F:\\", [0])]);

        var tamperedPlan = new WinPeDiskSelectionPlan(
            OsDisk: osDisk,
            DisksToWipe: [osDisk],
            SecondaryDisksToWipe: [],
            ProtectedDisks: [],
            UntouchedDisks: [],
            ResolvedLayout: WinPePartitionLayout.Gpt,
            ExpectedTargets: [WinPeDiskIdentity.FromDisk(osDisk)]);

        var result = WinPePartitionPlanner.Plan(
            snapshot,
            tamperedPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\", LocalImageSourceRoot: "F:\\"),
                LocalImage: new WinPeLocalImageMatch(@"F:\sources\install.esd", "install.esd", WinPeLocalImageFormat.Esd, 4 * GiB, ValidSha256, [])));

        Assert.False(result.IsSuccess);
        Assert.Contains("protegido", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StageOnTargetDiskWithShrinkablePartitionGeneratesSafeGuidBasedPlan()
    {
        var config = MakeConfig(WinPeImageSource.DownloadEsd, WinPeDownloadStrategy.StageOnTargetDisk);
        var osDisk = MakeDisk(0, sizeGb: 256, volumeRoots: ["C:\\"]);
        var (snapshot, diskPlan) = SelectSingleOsDisk(
            osDisk,
            config,
            extraVolumes: [new WinPeVolumeInfo("C:\\", [0])]);

        var image = MakeDownloadImage(sizeMb: 5000);
        var result = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartEfiId, 300 * MiB),
                    new WinPeExistingPartitionInfo(PartMsrId, 16 * MiB),
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 20000, AvailableFreeBytes: 40 * GiB),
                    new WinPeExistingPartitionInfo(PartRecId, 1000 * MiB, null, "NTFS", "Recovery"),
                ]));

        Assert.True(result.IsSuccess, result.Message);
        var plan = result.Value!;
        Assert.Equal(WinPePartitionStrategyResolved.StageOnTargetDisk, plan.Strategy);
        Assert.Equal(5000 + WinPePartitionPlanner.StageSlackMb, plan.RequiredStageMb);

        Assert.Equal(
            [
                WinPePartitionStepKind.DownloadImage,
                WinPePartitionStepKind.Countdown,
                WinPePartitionStepKind.RevalidateTarget,
                WinPePartitionStepKind.ShrinkAndCreateStagePartition,
                WinPePartitionStepKind.StageImageToPartition,
                WinPePartitionStepKind.RevalidateTarget,
                WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout,
                WinPePartitionStepKind.ApplyImage,
                WinPePartitionStepKind.FinalizeRemoveStageAndExtend,
            ],
            plan.Steps.Select(s => s.Kind).ToList());

        var shrink = plan.Steps.Single(s => s.Kind == WinPePartitionStepKind.ShrinkAndCreateStagePartition);
        Assert.Equal(PartWinId, shrink.TargetPartitionId);
        Assert.Equal('C', shrink.SourceVolumeLetter);

        var selective = plan.Steps.Single(s => s.Kind == WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout);
        Assert.Equal([PartEfiId, PartMsrId, PartWinId, PartRecId], selective.PartitionIdsToDelete);
        Assert.Equal('T', selective.StageVolumeLetter);
    }

    [Fact]
    public void StageOnTargetDiskRequiresFreeSpaceAndShrinkableForImagePlusStagePlusSlack()
    {
        // Ponto C: imagem 5000 MiB -> WP_STAGE = 5512 MiB -> MaxShrinkableMb exige >= 10512 MiB;
        // AvailableFreeBytes exige >= 5000 + 5512 + 256 = 10768 MiB.
        var config = MakeConfig(WinPeImageSource.DownloadEsd, WinPeDownloadStrategy.StageOnTargetDisk);
        var osDisk = MakeDisk(0, sizeGb: 256, volumeRoots: ["C:\\"]);
        var (snapshot, diskPlan) = SelectSingleOsDisk(
            osDisk,
            config,
            extraVolumes: [new WinPeVolumeInfo("C:\\", [0])]);
        var image = MakeDownloadImage(sizeMb: 5000);

        // MaxShrinkableMb cobre só WP_STAGE (5512), mas não WP_STAGE + imagem (10512) -> deve falhar!
        var insufficientShrink = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 7000, AvailableFreeBytes: 30 * GiB),
                ]));
        Assert.False(insufficientShrink.IsSuccess);

        // AvailableFreeBytes cobre imagem + folga (6000 MiB), mas não imagem + WP_STAGE + folga (10768 MiB) -> deve falhar!
        var insufficientFree = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 12000, AvailableFreeBytes: 9000 * MiB),
                ]));
        Assert.False(insufficientFree.IsSuccess);
    }

    [Fact]
    public void RejectsWhenRequiredDriveLettersS_W_T_R_AreInUseByNonReleasedVolumes()
    {
        // Ponto D: W:\ em uso pela mídia ISO (não pertence ao disco do SO) -> aborta antes de alterar qualquer disco.
        var config = MakeConfig(WinPeImageSource.LocalMedia);
        var osDisk = MakeDisk(0);
        var (snapshotWithW, diskPlanW) = SelectSingleOsDisk(
            osDisk,
            config,
            extraVolumes: [new WinPeVolumeInfo("W:\\", []), new WinPeVolumeInfo("E:\\", [])]);

        var conflictW = WinPePartitionPlanner.Plan(
            snapshotWithW,
            diskPlanW,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\", LocalImageSourceRoot: "E:\\"),
                LocalImage: new WinPeLocalImageMatch(@"E:\sources\install.wim", "install.wim", WinPeLocalImageFormat.Wim, 4 * GiB, null, [])));
        Assert.False(conflictW.IsSuccess);
        Assert.Contains("W:\\", conflictW.Message, StringComparison.OrdinalIgnoreCase);

        // Ponto D: T:\ já em uso no próprio disco do SO antes do shrink -> aborta!
        var stageConfig = MakeConfig(WinPeImageSource.DownloadEsd, WinPeDownloadStrategy.StageOnTargetDisk);
        var osDiskWithT = MakeDisk(0, sizeGb: 256, volumeRoots: ["C:\\", "T:\\"]);
        var (snapshotWithT, diskPlanT) = SelectSingleOsDisk(
            osDiskWithT,
            stageConfig,
            extraVolumes: [new WinPeVolumeInfo("C:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);

        var conflictT = WinPePartitionPlanner.Plan(
            snapshotWithT,
            diskPlanT,
            stageConfig,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: MakeDownloadImage(sizeMb: 5000),
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 20000, AvailableFreeBytes: 40 * GiB),
                ]));
        Assert.False(conflictT.IsSuccess);
        Assert.Contains("T:\\", conflictT.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WipeThenDownloadFormatsSecondaryDisksOnlyAfterImageIsDownloadedAndVerified()
    {
        // Ponto F: em wipeThenDownload, DownloadImage deve vir ANTES de formatar discos secundários.
        var config = MakeConfig(
            source: WinPeImageSource.DownloadEsd,
            strategy: WinPeDownloadStrategy.WipeThenDownload,
            wipeScope: WinPeWipeScope.AllInternal);
        var osDisk = MakeDisk(0, sizeGb: 256, bus: WinPeStorageBusType.Nvme, seekPenalty: false);
        var dataDisk = MakeDisk(1, sizeGb: 1000, bus: WinPeStorageBusType.Sata, seekPenalty: true);
        var (snapshot, diskPlan) = SelectSingleOsDisk(osDisk, config, extraDisks: [dataDisk]);

        var result = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: true,
                DownloadImage: MakeDownloadImage(sizeMb: 4000)));

        Assert.True(result.IsSuccess, result.Message);
        var kinds = result.Value!.Steps.Select(s => s.Kind).ToList();
        Assert.Equal(
            [
                WinPePartitionStepKind.Countdown,
                WinPePartitionStepKind.RevalidateTarget,
                WinPePartitionStepKind.CleanAndCreateOsLayout,
                WinPePartitionStepKind.DownloadImage,
                WinPePartitionStepKind.RevalidateTarget,
                WinPePartitionStepKind.CleanAndCreateSecondaryDataDisk,
                WinPePartitionStepKind.ApplyImage,
                WinPePartitionStepKind.CleanupStageFolder,
            ],
            kinds);
    }

    [Fact]
    public void LocalMediaVerifiesImageBeforeCountdown()
    {
        // Ponto G: VerifyLocalImage deve preceder Countdown.
        var config = MakeConfig(source: WinPeImageSource.LocalMedia, wipeScope: WinPeWipeScope.AllInternal);
        var osDisk = MakeDisk(0, sizeGb: 256, bus: WinPeStorageBusType.Nvme, seekPenalty: false);
        var dataDisk = MakeDisk(1, sizeGb: 1000, bus: WinPeStorageBusType.Sata, seekPenalty: true);
        var (snapshot, diskPlan) = SelectSingleOsDisk(
            osDisk,
            config,
            extraDisks: [dataDisk],
            extraVolumes: [new WinPeVolumeInfo("E:\\", [])]);

        var result = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\", LocalImageSourceRoot: "E:\\"),
                LocalImage: new WinPeLocalImageMatch(
                    ImagePath: @"E:\sources\install.swm",
                    FileName: "install.swm",
                    Format: WinPeLocalImageFormat.Swm,
                    SizeBytes: 5 * GiB,
                    Sha256: null,
                    SplitPartPaths: [@"E:\sources\install.swm", @"E:\sources\install2.swm"])));

        Assert.True(result.IsSuccess, result.Message);
        var kinds = result.Value!.Steps.Select(s => s.Kind).ToList();
        Assert.Equal(WinPePartitionStepKind.VerifyLocalImage, kinds[0]);
        Assert.Equal(WinPePartitionStepKind.Countdown, kinds[1]);
    }

    [Fact]
    public async Task StageRecoveryDetectorValidatesGuidAndPlannerResumesWithoutRedownload()
    {
        var config = MakeConfig(WinPeImageSource.DownloadEsd, WinPeDownloadStrategy.StageOnTargetDisk);
        var osDisk = MakeDisk(0, sizeGb: 256, serial: "NVME-XYZ", volumeRoots: ["T:\\"]);
        var (snapshot, diskPlan) = SelectSingleOsDisk(
            osDisk,
            config,
            extraVolumes: [new WinPeVolumeInfo("T:\\", [0])]);

        var state = new WinPeStageState
        {
            MediaId = TestMediaId,
            EsdFileName = "install.esd",
            Hash = ValidSha256,
            SizeBytes = 5000 * MiB,
            TargetDiskNumber = 0,
            TargetDiskSerial = "NVME-XYZ",
            TargetDiskModel = osDisk.Model,
            StagePartitionId = PartStageId,
            CreatedAtUtc = "2026-12-26T12:00:00Z",
        };

        var fakeFs = new FakePartitionFileSystem();
        fakeFs.AddFile(@"T:\_WinProvisionStage\stage-state.json", WinPeConfigSerializer.SerializeStageState(state));
        fakeFs.AddBinaryFile(@"T:\_WinProvisionStage\install.esd", 5000 * MiB, ValidSha256);

        var partitions = new List<WinPeExistingPartitionInfo>
        {
            new(PartEfiId, 300 * MiB),
            new(PartMsrId, 16 * MiB),
            new(PartWinId, 180 * GiB, null, "NTFS", "Windows"),
            new(PartStageId, 6000 * MiB, "T:\\", "NTFS", "WP_STAGE"),
        };

        var detector = new WinPeStageRecoveryDetector(fakeFs);
        var detected = await detector.DetectAsync(osDisk, partitions, TestMediaId);
        Assert.True(detected.IsSuccess, detected.Message);
        Assert.NotNull(detected.Value);
        Assert.Equal(PartStageId, detected.Value!.StagePartitionId);

        var planResult = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext(ConfigMediaRoot: "M:\\"),
                NetworkVerified: false,
                OsDiskExistingPartitions: partitions,
                StageRecovery: detected.Value));

        Assert.True(planResult.IsSuccess, planResult.Message);
        var plan = planResult.Value!;
        Assert.Equal(WinPePartitionStrategyResolved.StageOnTargetDiskResume, plan.Strategy);
        Assert.DoesNotContain(plan.Steps, s => s.Kind == WinPePartitionStepKind.DownloadImage);

        var selective = plan.Steps.Single(s => s.Kind == WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout);
        Assert.Equal(PartStageId, selective.PreservePartitionId);
        Assert.DoesNotContain(PartStageId, selective.PartitionIdsToDelete!);
        Assert.Equal([PartEfiId, PartMsrId, PartWinId], selective.PartitionIdsToDelete);
    }

    [Fact]
    public void DiskpartScriptBuilderUsesSelectVolumeAsciiLabelsAndShrinkDesiredMinimum()
    {
        // Ponto B: SHRINK e SHRINK QUERYMAX selecionam por SELECT VOLUME (nunca SELECT PARTITION).
        var query = WinPeDiskpartScriptBuilder.BuildQueryShrinkMaxScript('c');
        Assert.True(query.IsSuccess, query.Message);
        Assert.Contains("SELECT VOLUME C", query.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT PARTITION", query.Value, StringComparison.OrdinalIgnoreCase);

        var shrink = WinPeDiskpartScriptBuilder.BuildShrinkAndCreateStageScript(0, 'c', 5512, 't');
        Assert.True(shrink.IsSuccess, shrink.Message);
        Assert.Contains("SELECT VOLUME C", shrink.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT PARTITION", shrink.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SHRINK DESIRED=5512 MINIMUM=5512", shrink.Value, StringComparison.Ordinal);
        Assert.Contains("LABEL=\"WP_STAGE\"", shrink.Value, StringComparison.Ordinal);
        Assert.Contains("ASSIGN LETTER=T", shrink.Value, StringComparison.Ordinal);

        // Ponto B: criação preservando WP_STAGE não tem CLEAN nem DELETE PARTITION.
        var createPreserving = WinPeDiskpartScriptBuilder.BuildCreateGptOsLayoutPreservingStageScript(0, 300, 'S', 'W');
        Assert.True(createPreserving.IsSuccess, createPreserving.Message);
        Assert.DoesNotContain("CLEAN", createPreserving.Value, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE", createPreserving.Value, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELECT PARTITION", createPreserving.Value, StringComparison.OrdinalIgnoreCase);

        // Ponto H: CLEAN com Recovery usa SHRINK DESIRED=x MINIMUM=x.
        var cleanWithRec = WinPeDiskpartScriptBuilder.BuildCleanAndCreateGptOsLayoutScript(0, 300, 1000, 'S', 'W', 'R');
        Assert.True(cleanWithRec.IsSuccess, cleanWithRec.Message);
        Assert.Contains("SHRINK DESIRED=1000 MINIMUM=1000", cleanWithRec.Value, StringComparison.Ordinal);

        // Ponto H: rótulos de volume exigem somente ASCII imprimível.
        Assert.True(WinPeDiskpartScriptBuilder.IsValidSecondaryVolumeLabel("Data-2"));
        Assert.False(WinPeDiskpartScriptBuilder.IsValidSecondaryVolumeLabel("Dados-Açúcar"));
        Assert.False(WinPeDiskpartScriptBuilder.IsValidSecondaryVolumeLabel("Data™"));
        Assert.False(WinPeDiskpartScriptBuilder.BuildCleanAndCreateGptSecondaryDataScript(1, "Dados-Café").IsSuccess);
    }

    [Fact]
    public void StorageParsersExtractGptPartitionIdsAndFilterLayoutKeepingOnlyStage()
    {
        // Ponto B: testa parsing de DRIVE_LAYOUT_INFORMATION_EX e reconstrução filtrada mantendo só WP_STAGE.
        const int count = 3;
        var buffer = new byte[Win32StorageParsers.DriveLayoutHeaderSize + (count * Win32StorageParsers.PartitionEntrySize)];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), 1u); // GPT
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), count);

        void WriteGptEntry(int index, int partNum, long offset, long length, Guid typeGuid, Guid idGuid)
        {
            var baseOff = Win32StorageParsers.DriveLayoutHeaderSize + (index * Win32StorageParsers.PartitionEntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(baseOff, 4), 1u);
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(baseOff + 8, 8), offset);
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(baseOff + 16, 8), length);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(baseOff + 24, 4), (uint)partNum);
            typeGuid.TryWriteBytes(buffer.AsSpan(baseOff + 32, 16));
            idGuid.TryWriteBytes(buffer.AsSpan(baseOff + 48, 16));
        }

        var basicDataType = Guid.Parse("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
        WriteGptEntry(0, 1, 1024 * 1024, 300 * MiB, Guid.Parse("c12a7328-f81f-11d2-ba4b-00a0c93ec93b"), PartEfiId);
        WriteGptEntry(1, 2, 301 * MiB, 200 * GiB, basicDataType, PartWinId);
        WriteGptEntry(2, 3, 201 * GiB, 6000 * MiB, basicDataType, PartStageId);

        Assert.True(Win32StorageParsers.TryParseDriveLayoutEx(buffer, out var parsed));
        Assert.Equal(WinPeDiskPartitionStyle.Gpt, parsed.PartitionStyle);
        Assert.Equal(3, parsed.PartitionCount);
        Assert.Equal([PartEfiId, PartWinId, PartStageId], parsed.Partitions.Select(p => p.PartitionId));

        var keep = new HashSet<Guid> { PartStageId };
        Assert.True(Win32StorageParsers.TryBuildFilteredGptDriveLayoutEx(buffer, keep, out var filtered, out var allIds));
        Assert.Equal([PartEfiId, PartWinId, PartStageId], allIds);

        Assert.True(Win32StorageParsers.TryParseDriveLayoutEx(filtered, out var reparsed));
        Assert.Single(reparsed.Partitions);
        Assert.Equal(PartStageId, reparsed.Partitions[0].PartitionId);
        Assert.Equal(1, filtered[Win32StorageParsers.DriveLayoutHeaderSize + 28]); // RewritePartition == 1
    }

    internal sealed class FakePartitionFileSystem : IWinPePartitionFileSystem
    {
        private readonly Dictionary<string, string> _textFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (long Length, string Hash)> _binaryFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, string content)
        {
            _textFiles[path] = content;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public void AddBinaryFile(string path, long length, string hash)
        {
            _binaryFiles[path] = (length, hash);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public bool FileExists(string path) => _textFiles.ContainsKey(path) || _binaryFiles.ContainsKey(path);
        public void CreateDirectory(string path) => _dirs.Add(path);
        public string? ReadAllText(string path) => _textFiles.TryGetValue(path, out var text) ? text : null;

        public byte[]? ReadAllBytes(string path) => ReadAllText(path) is { } text ? System.Text.Encoding.UTF8.GetBytes(text) : null;

        /// <summary>Gravar um arquivo com este fim falha, como num volume com problema.</summary>
        public string? FailingWriteSuffix { get; set; }

        public void WriteAllText(string path, string content)
        {
            if (FailingWriteSuffix is { } suffix && path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("falha simulada de gravação.");
            AddFile(path, content);
        }

        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_binaryFiles.TryGetValue(sourcePath, out var bin))
                AddBinaryFile(destinationPath, bin.Length, bin.Hash);
            else if (_textFiles.TryGetValue(sourcePath, out var text))
                AddFile(destinationPath, text);
            else
                throw new FileNotFoundException("Arquivo fake não encontrado.", sourcePath);
            return Task.CompletedTask;
        }

        public void DeleteFile(string path)
        {
            _textFiles.Remove(path);
            _binaryFiles.Remove(path);
        }

        public void DeleteDirectory(string path, bool recursive)
        {
            _dirs.Remove(path);
            if (!recursive)
                return;

            var prefix = path.EndsWith('\\') ? path : path + "\\";
            foreach (var key in _textFiles.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                _textFiles.Remove(key);
            foreach (var key in _binaryFiles.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                _binaryFiles.Remove(key);
        }

        public long GetFileLength(string path) =>
            _binaryFiles.TryGetValue(path, out var bin)
                ? bin.Length
                : _textFiles.TryGetValue(path, out var text)
                    ? text.Length
                    : throw new FileNotFoundException("Arquivo fake não encontrado.", path);

        public long? GetAvailableFreeSpace(string volumeRoot) => 100L * 1024 * 1024 * 1024;

        public Task<string> ComputeHashHexAsync(string path, bool useSha256, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_binaryFiles.TryGetValue(path, out var bin))
                return Task.FromResult(bin.Hash);
            throw new FileNotFoundException("Arquivo binário fake não encontrado.", path);
        }
    }
}
