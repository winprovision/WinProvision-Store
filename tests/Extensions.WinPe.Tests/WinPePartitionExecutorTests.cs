using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPePartitionExecutorTests
{
    internal const long GiB = WinPeDiskSelector.BytesPerGiB;
    internal const long MiB = WinPePartitionPlanner.BytesPerMiB;
    private static readonly Guid TestMediaId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    internal static readonly Guid PartEfiId = Guid.Parse("00000001-0000-0000-0000-000000000001");
    internal static readonly Guid PartMsrId = Guid.Parse("00000002-0000-0000-0000-000000000002");
    internal static readonly Guid PartWinId = Guid.Parse("00000003-0000-0000-0000-000000000003");
    internal static readonly Guid PartStageId = Guid.Parse("00000005-0000-0000-0000-000000000005");
    internal static readonly Guid PartUnexpectedId = Guid.Parse("00000099-0000-0000-0000-000000000099");
    internal static readonly Guid NewEfiId = Guid.Parse("10000001-0000-0000-0000-000000000001");
    internal static readonly Guid NewMsrId = Guid.Parse("10000002-0000-0000-0000-000000000002");
    internal static readonly Guid NewWinId = Guid.Parse("10000003-0000-0000-0000-000000000003");
    internal static readonly Guid NewRecId = Guid.Parse("10000004-0000-0000-0000-000000000004");
    private static readonly string ValidSha256 = new('b', 64);

    internal static WindowsImage MakeImage(long sizeMb = 4096) =>
        new(
            FileName: "install.esd",
            LanguageCode: "pt-br",
            Architecture: "x64",
            Editions: ["Professional"],
            SizeBytes: sizeMb * MiB,
            Hash: ValidSha256,
            Source: new Uri("http://dl.delivery.mp.microsoft.com/filestreamingservice/files/install.esd"));

    internal static WinPeDiskInfo MakeDisk(
        int number,
        long sizeGb = 256,
        string? serial = null,
        WinPeDiskPartitionStyle style = WinPeDiskPartitionStyle.Gpt,
        int partitions = 3,
        IReadOnlyList<string>? volumeRoots = null,
        IReadOnlyList<WinPeDiskPartitionEntry>? partitionEntries = null,
        WinPeStorageBusType bus = WinPeStorageBusType.Nvme,
        bool? seekPenalty = false) =>
        new(
            DiskNumber: number,
            Model: $"Disk-{number}",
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

    internal static WinPeAutonomousConfig MakeConfig(
        WinPeImageSource source = WinPeImageSource.DownloadEsd,
        WinPeDownloadStrategy strategy = WinPeDownloadStrategy.StageOnTargetDisk,
        WinPeWipeScope wipeScope = WinPeWipeScope.OsDiskOnly) =>
        new()
        {
            MediaId = TestMediaId,
            Image = new WinPeImageConfig
            {
                Source = source,
                Download = new WinPeDownloadImageConfig
                {
                    Strategy = strategy,
                    DeleteCacheAfterApply = true,
                },
                Local = new WinPeLocalImageConfig { EditionId = "Professional" },
            },
            Disk = new WinPeDiskConfig
            {
                WipeScope = wipeScope,
                SystemPartitionMb = 300,
                Recovery = WinPeRecoveryMode.Partition,
                RecoveryPartitionMb = 1000,
            },
            Safety = new WinPeSafetyConfig { CountdownSeconds = 30 },
        };

    internal static IReadOnlyList<WinPeDiskPartitionEntry> InitialOsPartitions() =>
    [
        new(1, PartEfiId, Guid.Empty, 1 * MiB, 300 * MiB),
        new(2, PartMsrId, Guid.Empty, 301 * MiB, 16 * MiB),
        new(3, PartWinId, Guid.Empty, 317 * MiB, 200 * GiB, "C:\\"),
    ];

    [Fact]
    public async Task StageOnTargetDiskUsesTempScriptFileGuidEditorAndDeletesScriptAfterward()
    {
        // Testa Pontos A e B ponta a ponta: /s <arquivo> (sem StandardInput), arquivo apagado depois,
        // exclusão seletiva via IWinPeGptLayoutEditor por GUID, e verificação de snapshot.
        var config = MakeConfig();
        var image = MakeImage();
        var osDisk = MakeDisk(0, volumeRoots: ["C:\\"], partitionEntries: InitialOsPartitions());
        var initialSnapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0])]);

        var diskPlan = WinPeDiskSelector.Select(initialSnapshot, config.Disk, new WinPeDiskSelectionContext("M:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            initialSnapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartEfiId, 300 * MiB),
                    new WinPeExistingPartitionInfo(PartMsrId, 16 * MiB),
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 20000, AvailableFreeBytes: 40 * GiB),
                ])).Value!;

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        var currentSnapshot = initialSnapshot;
        var executedScripts = new List<(string Path, string Content)>();
        WinPeSelectiveDeleteGptRequest? capturedDeleteRequest = null;

        var runner = new FakeProcessRunner((options, ct) =>
        {
            // Ponto A: nunca StandardInput; sempre /s <arquivo> com CloseStandardInput=true.
            Assert.Null(options.StandardInput);
            Assert.True(options.CloseStandardInput);
            Assert.Equal(2, options.Arguments.Count);
            Assert.Equal("/s", options.Arguments[0]);

            // Ponto E: nunca repassar CancellationToken cancelável para diskpart.
            Assert.False(ct.CanBeCanceled);

            var scriptPath = options.Arguments[1];
            Assert.True(fs.FileExists(scriptPath));
            var script = fs.ReadAllText(scriptPath)!;
            executedScripts.Add((scriptPath, script));

            if (script.Contains("LABEL=\"WP_STAGE\"", StringComparison.Ordinal))
            {
                currentSnapshot = new WinPeDiskProbeSnapshot(
                    WinPeFirmwareType.Uefi,
                    null,
                    [osDisk with
                    {
                        PartitionCount = 4,
                        VolumeRoots = ["C:\\", "T:\\"],
                        Partitions =
                        [
                            .. InitialOsPartitions(),
                            new WinPeDiskPartitionEntry(4, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\"),
                        ],
                    }],
                    [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);
            }
            else if (script.Contains("LABEL=\"Windows\"", StringComparison.Ordinal))
            {
                currentSnapshot = new WinPeDiskProbeSnapshot(
                    WinPeFirmwareType.Uefi,
                    null,
                    [osDisk with
                    {
                        PartitionCount = 4,
                        VolumeRoots = ["S:\\", "W:\\", "T:\\"],
                        Partitions =
                        [
                            new(1, NewEfiId, Guid.Empty, 1 * MiB, 300 * MiB, "S:\\"),
                            new(2, NewMsrId, Guid.Empty, 301 * MiB, 16 * MiB),
                            new(3, NewWinId, Guid.Empty, 317 * MiB, 190 * GiB, "W:\\"),
                            new(4, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\"),
                        ],
                    }],
                    [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("S:\\", [0]), new WinPeVolumeInfo("W:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);
            }
            else if (script.Contains("EXTEND", StringComparison.Ordinal))
            {
                currentSnapshot = new WinPeDiskProbeSnapshot(
                    WinPeFirmwareType.Uefi,
                    null,
                    [osDisk with
                    {
                        PartitionCount = 4,
                        VolumeRoots = ["S:\\", "W:\\", "R:\\"],
                        Partitions =
                        [
                            new(1, NewEfiId, Guid.Empty, 1 * MiB, 300 * MiB, "S:\\"),
                            new(2, NewMsrId, Guid.Empty, 301 * MiB, 16 * MiB),
                            new(3, NewWinId, Guid.Empty, 317 * MiB, 250 * GiB, "W:\\"),
                            new(4, NewRecId, Guid.Empty, 251 * GiB, 1000 * MiB, "R:\\"),
                        ],
                    }],
                    [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("S:\\", [0]), new WinPeVolumeInfo("W:\\", [0]), new WinPeVolumeInfo("R:\\", [0])]);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var gptEditor = new FakeGptLayoutEditor(req =>
        {
            capturedDeleteRequest = req;
            currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk with
                {
                    PartitionCount = 1,
                    VolumeRoots = ["T:\\"],
                    Partitions = [new WinPeDiskPartitionEntry(1, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\")],
                }],
                [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("T:\\", [0])]);
            return OperationResult.Ok();
        });

        var downloader = new FakeDownloader((img, dir) =>
        {
            var path = Path.Combine(dir, img.FileName);
            fs.AddBinaryFile(path, img.SizeBytes, img.Hash);
            return OperationResults.Ok(path);
        });

        var executor = new WinPePartitionExecutor(
            runner,
            new FakeDiskProbe(() => currentSnapshot),
            fs,
            new FakeCountdownGuard(() => OperationResult.Ok()),
            new FakeImageApplier(_ => OperationResult.Ok()),
            downloader,
            gptEditor,
            scriptTempDirectory: @"X:\Temp");

        var result = await executor.ExecuteAsync(plan, config);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(3, executedScripts.Count);
        Assert.NotNull(capturedDeleteRequest);
        Assert.Equal(PartStageId, capturedDeleteRequest!.PreservePartitionId);
        Assert.Equal([PartEfiId, PartMsrId, PartWinId], capturedDeleteRequest.ExpectedOldPartitionIds);

        // Ponto A: todos os arquivos temporários de script foram removidos após o diskpart.
        Assert.All(executedScripts, s => Assert.False(fs.FileExists(s.Path)));
        // Ponto B: nenhum script usou SELECT PARTITION.
        Assert.All(executedScripts, s => Assert.DoesNotContain("SELECT PARTITION", s.Content, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SelectiveDeleteAbortsIfCurrentPartitionSetDoesNotMatchExpectedOldPlusStage()
    {
        // Ponto B: se surgir uma partição inesperada antes da exclusão seletiva, aborta sem chamar IWinPeGptLayoutEditor.
        var config = MakeConfig();
        var image = MakeImage();
        var osDisk = MakeDisk(0, volumeRoots: ["C:\\"], partitionEntries: InitialOsPartitions());
        var initialSnapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0])]);

        var diskPlan = WinPeDiskSelector.Select(initialSnapshot, config.Disk, new WinPeDiskSelectionContext("M:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            initialSnapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartEfiId, 300 * MiB),
                    new WinPeExistingPartitionInfo(PartMsrId, 16 * MiB),
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 20000, AvailableFreeBytes: 40 * GiB),
                ])).Value!;

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        var currentSnapshot = initialSnapshot;
        var editorCalled = false;

        var runner = new FakeProcessRunner((options, _) =>
        {
            // Após SHRINK, simula uma partição extra inesperada (PartUnexpectedId) na tabela GPT.
            currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk with
                {
                    PartitionCount = 5,
                    VolumeRoots = ["C:\\", "T:\\"],
                    Partitions =
                    [
                        .. InitialOsPartitions(),
                        new WinPeDiskPartitionEntry(4, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\"),
                        new WinPeDiskPartitionEntry(5, PartUnexpectedId, Guid.Empty, 206 * GiB, 1 * GiB),
                    ],
                }],
                [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var executor = new WinPePartitionExecutor(
            runner,
            new FakeDiskProbe(() => currentSnapshot),
            fs,
            new FakeCountdownGuard(() => OperationResult.Ok()),
            new FakeImageApplier(_ => OperationResult.Ok()),
            new FakeDownloader((img, dir) =>
            {
                var path = Path.Combine(dir, img.FileName);
                fs.AddBinaryFile(path, img.SizeBytes, img.Hash);
                return OperationResults.Ok(path);
            }),
            new FakeGptLayoutEditor(_ =>
            {
                editorCalled = true;
                return OperationResult.Ok();
            }),
            scriptTempDirectory: @"X:\Temp");

        var result = await executor.ExecuteAsync(plan, config);

        Assert.False(result.IsSuccess);
        Assert.False(editorCalled);
        Assert.Equal(WinPePartitionStepKind.SelectiveDeleteAndCreateOsLayout, result.Value!.FailedStep);
        Assert.True(result.Value.StagePreserved);
    }

    [Fact]
    public async Task LocalMediaMissingOrWrongSizeSwmFailsBeforeCountdown()
    {
        // Ponto G: parte .swm ausente falha em VerifyLocalImage ANTES do Countdown.
        var config = MakeConfig(WinPeImageSource.LocalMedia);
        var osDisk = MakeDisk(0);
        var snapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("E:\\", [])]);

        var diskPlan = WinPeDiskSelector.Select(snapshot, config.Disk, new WinPeDiskSelectionContext("M:\\", "E:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            snapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\", "E:\\"),
                LocalImage: new WinPeLocalImageMatch(
                    @"E:\sources\install.swm",
                    "install.swm",
                    WinPeLocalImageFormat.Swm,
                    5 * GiB,
                    null,
                    [@"E:\sources\install.swm", @"E:\sources\install2.swm"]))).Value!;

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        fs.AddBinaryFile(@"E:\sources\install.swm", 3 * GiB, ValidSha256);
        // Falta install2.swm!

        var countdownCalled = false;
        var executor = new WinPePartitionExecutor(
            new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false)),
            new FakeDiskProbe(() => snapshot),
            fs,
            new FakeCountdownGuard(() =>
            {
                countdownCalled = true;
                return OperationResult.Ok();
            }),
            new FakeImageApplier(_ => OperationResult.Ok()));

        var result = await executor.ExecuteAsync(plan, config);

        Assert.False(result.IsSuccess);
        Assert.False(countdownCalled);
        Assert.Equal(WinPePartitionStepKind.VerifyLocalImage, result.Value!.FailedStep);
        Assert.Equal(WinPeDiskExecutionState.Intact, result.Value.FinalOsDiskState);
    }

    [Fact]
    public async Task WipeThenDownloadFailureLeavesSecondaryDisksIntact()
    {
        // Ponto F: se DownloadImage falhar em wipeThenDownload, disco secundário nunca é tocado.
        var config = MakeConfig(
            source: WinPeImageSource.DownloadEsd,
            strategy: WinPeDownloadStrategy.WipeThenDownload,
            wipeScope: WinPeWipeScope.AllInternal);
        var osDisk = MakeDisk(0, bus: WinPeStorageBusType.Nvme, seekPenalty: false);
        var dataDisk = MakeDisk(1, bus: WinPeStorageBusType.Sata, seekPenalty: true);
        var initialSnapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk, dataDisk],
            [new WinPeVolumeInfo("M:\\", [])]);

        var diskPlan = WinPeDiskSelector.Select(initialSnapshot, config.Disk, new WinPeDiskSelectionContext("M:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            initialSnapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\"),
                NetworkVerified: true,
                DownloadImage: MakeImage())).Value!;

        var currentSnapshot = initialSnapshot;
        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        var scripts = new List<string>();

        var runner = new FakeProcessRunner((options, _) =>
        {
            scripts.Add(fs.ReadAllText(options.Arguments[1])!);
            currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk with { PartitionCount = 4, VolumeRoots = ["S:\\", "W:\\", "R:\\"] }, dataDisk],
                [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("S:\\", [0]), new WinPeVolumeInfo("W:\\", [0]), new WinPeVolumeInfo("R:\\", [0])]);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var executor = new WinPePartitionExecutor(
            runner,
            new FakeDiskProbe(() => currentSnapshot),
            fs,
            new FakeCountdownGuard(() => OperationResult.Ok()),
            new FakeImageApplier(_ => OperationResult.Ok()),
            new FakeDownloader((_, _) => OperationResults.Fail<string>(OperationErrorCode.NetworkUnavailable, "Queda de rede simulada.")),
            scriptTempDirectory: @"X:\Temp");

        var result = await executor.ExecuteAsync(plan, config);

        Assert.False(result.IsSuccess);
        Assert.Equal(WinPePartitionStepKind.DownloadImage, result.Value!.FailedStep);
        Assert.Single(scripts);
        Assert.DoesNotContain(scripts, s => s.Contains("SELECT DISK 1", StringComparison.Ordinal));
        Assert.Equal(WinPeDiskExecutionState.Intact, result.Value.DiskStates[1]);
    }

    [Fact]
    public async Task CancellationRequestedDuringDiskpartOnlyStopsBetweenSteps()
    {
        // Ponto E: cancelamento disparado durante diskpart não mata o diskpart (token é None) e só interrompe no próximo passo.
        var config = MakeConfig(WinPeImageSource.LocalMedia);
        var osDisk = MakeDisk(0);
        var initialSnapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("E:\\", [])]);

        var diskPlan = WinPeDiskSelector.Select(initialSnapshot, config.Disk, new WinPeDiskSelectionContext("M:\\", "E:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            initialSnapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\", "E:\\"),
                LocalImage: new WinPeLocalImageMatch(@"E:\sources\install.wim", "install.wim", WinPeLocalImageFormat.Wim, 4 * GiB, null, []))).Value!;

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        fs.AddBinaryFile(@"E:\sources\install.wim", 4 * GiB, ValidSha256);

        using var cts = new CancellationTokenSource();
        var currentSnapshot = initialSnapshot;
        var applyCalled = false;

        var runner = new FakeProcessRunner((_, ct) =>
        {
            Assert.False(ct.CanBeCanceled);
            cts.Cancel(); // Cancela enquanto diskpart executa.
            currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk with { PartitionCount = 4, VolumeRoots = ["S:\\", "W:\\", "R:\\"] }],
                [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("E:\\", []), new WinPeVolumeInfo("S:\\", [0]), new WinPeVolumeInfo("W:\\", [0]), new WinPeVolumeInfo("R:\\", [0])]);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var executor = new WinPePartitionExecutor(
            runner,
            new FakeDiskProbe(() => currentSnapshot),
            fs,
            new FakeCountdownGuard(() => OperationResult.Ok()),
            new FakeImageApplier(_ =>
            {
                applyCalled = true;
                return OperationResult.Ok();
            }),
            scriptTempDirectory: @"X:\Temp");

        var result = await executor.ExecuteAsync(plan, config, cancellationToken: cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.False(applyCalled);
        Assert.Equal(WinPePartitionStepKind.CleanAndCreateOsLayout, result.Value!.LastCompletedStep);
        Assert.Equal(WinPePartitionStepKind.ApplyImage, result.Value.FailedStep);
        Assert.Equal(WinPeDiskExecutionState.OsLayoutCreated, result.Value.FinalOsDiskState);
    }

    [Fact]
    public async Task FinalizeRemoveStageRefusesDeletionWhenLetterDoesNotMatchStageGuid()
    {
        // Pendência do Bloco 5: se T:\ apontar para outro GUID (não o PartStageId planejado), recusa apagar WP_STAGE.
        var config = MakeConfig();
        var image = MakeImage();
        var osDisk = MakeDisk(0, volumeRoots: ["C:\\"], partitionEntries: InitialOsPartitions());
        var initialSnapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [osDisk],
            [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0])]);

        var diskPlan = WinPeDiskSelector.Select(initialSnapshot, config.Disk, new WinPeDiskSelectionContext("M:\\")).Value!;
        var plan = WinPePartitionPlanner.Plan(
            initialSnapshot,
            diskPlan,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: new WinPeDiskSelectionContext("M:\\"),
                NetworkVerified: true,
                DownloadImage: image,
                OsDiskExistingPartitions:
                [
                    new WinPeExistingPartitionInfo(PartEfiId, 300 * MiB),
                    new WinPeExistingPartitionInfo(PartMsrId, 16 * MiB),
                    new WinPeExistingPartitionInfo(PartWinId, 200 * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 20000, AvailableFreeBytes: 40 * GiB),
                ])).Value!;

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        var currentSnapshot = initialSnapshot;
        var deleteStageScriptRan = false;

        var runner = new FakeProcessRunner((options, _) =>
        {
            var script = fs.ReadAllText(options.Arguments[1])!;
            if (script.Contains("DELETE PARTITION OVERRIDE", StringComparison.OrdinalIgnoreCase))
            {
                deleteStageScriptRan = true;
                return new ProcessRunResult(0, string.Empty, string.Empty, false);
            }

            if (script.Contains("LABEL=\"WP_STAGE\"", StringComparison.Ordinal))
            {
                currentSnapshot = new WinPeDiskProbeSnapshot(
                    WinPeFirmwareType.Uefi,
                    null,
                    [osDisk with
                    {
                        PartitionCount = 4,
                        VolumeRoots = ["C:\\", "T:\\"],
                        Partitions =
                        [
                            .. InitialOsPartitions(),
                            new WinPeDiskPartitionEntry(4, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\"),
                        ],
                    }],
                    [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("C:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);
            }
            else if (script.Contains("LABEL=\"Windows\"", StringComparison.Ordinal))
            {
                // Simula que após criar o layout, T:\ acabou associado a outro GUID (PartUnexpectedId) em vez de PartStageId.
                currentSnapshot = new WinPeDiskProbeSnapshot(
                    WinPeFirmwareType.Uefi,
                    null,
                    [osDisk with
                    {
                        PartitionCount = 4,
                        VolumeRoots = ["S:\\", "W:\\", "T:\\"],
                        Partitions =
                        [
                            new(1, NewEfiId, Guid.Empty, 1 * MiB, 300 * MiB, "S:\\"),
                            new(2, NewMsrId, Guid.Empty, 301 * MiB, 16 * MiB),
                            new(3, NewWinId, Guid.Empty, 317 * MiB, 190 * GiB, "W:\\"),
                            new(4, PartUnexpectedId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\"),
                        ],
                    }],
                    [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("S:\\", [0]), new WinPeVolumeInfo("W:\\", [0]), new WinPeVolumeInfo("T:\\", [0])]);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var gptEditor = new FakeGptLayoutEditor(_ =>
        {
            currentSnapshot = new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [osDisk with
                {
                    PartitionCount = 1,
                    VolumeRoots = ["T:\\"],
                    Partitions = [new WinPeDiskPartitionEntry(1, PartStageId, Guid.Empty, 201 * GiB, 5 * GiB, "T:\\")],
                }],
                [new WinPeVolumeInfo("M:\\", []), new WinPeVolumeInfo("T:\\", [0])]);
            return OperationResult.Ok();
        });

        var executor = new WinPePartitionExecutor(
            runner,
            new FakeDiskProbe(() => currentSnapshot),
            fs,
            new FakeCountdownGuard(() => OperationResult.Ok()),
            new FakeImageApplier(_ => OperationResult.Ok()),
            new FakeDownloader((img, dir) =>
            {
                var path = Path.Combine(dir, img.FileName);
                fs.AddBinaryFile(path, img.SizeBytes, img.Hash);
                return OperationResults.Ok(path);
            }),
            gptEditor,
            scriptTempDirectory: @"X:\Temp");

        var result = await executor.ExecuteAsync(plan, config);

        Assert.False(result.IsSuccess);
        Assert.False(deleteStageScriptRan);
        Assert.Equal(WinPePartitionStepKind.FinalizeRemoveStageAndExtend, result.Value!.FailedStep);
        Assert.Contains("não foi confirmado como a WP_STAGE", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class FakeProcessRunner(Func<ProcessRunOptions, CancellationToken, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(options, cancellationToken));
        }
    }

    internal sealed class FakeDiskProbe(Func<WinPeDiskProbeSnapshot> provider) : IWinPeDiskProbe
    {
        public Task<OperationResult<WinPeDiskProbeSnapshot>> ProbeAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(OperationResults.Ok(provider()));
        }
    }

    internal sealed class FakeGptLayoutEditor(Func<WinPeSelectiveDeleteGptRequest, OperationResult> handler) : IWinPeGptLayoutEditor
    {
        public Task<OperationResult> DeletePartitionsExceptAsync(WinPeSelectiveDeleteGptRequest request) =>
            Task.FromResult(handler(request));
    }

    internal sealed class FakeDownloader(Func<WindowsImage, string, OperationResult<string>> handler) : IWindowsImageDownloader
    {
        public Task<OperationResult<string>> DownloadAsync(
            WindowsImage image,
            string directory,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(image, directory));
        }
    }

    internal sealed class FakeCountdownGuard(Func<OperationResult> handler) : IWinPeCountdownGuard
    {
        public Task<OperationResult> WaitAsync(int seconds, WinPePartitionPlan plan, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler());
        }
    }

    internal sealed class FakeImageApplier(Func<WinPeImageApplyRequest, OperationResult> handler) : IWinPeImageApplier
    {
        public Task<OperationResult> ApplyAsync(
            WinPeImageApplyRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(request));
        }
    }
}
