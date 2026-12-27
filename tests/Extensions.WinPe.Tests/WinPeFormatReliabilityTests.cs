using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;
using static Extensions.WinPe.Tests.WinPePartitionExecutorTests;

namespace Extensions.WinPe.Tests;

/// <summary>Falhas passageiras e interrupções durante o particionamento e a formatação.</summary>
public sealed class WinPeFormatReliabilityTests
{
    private static readonly ProcessRunResult Success = new(0, string.Empty, string.Empty, false);
    private static readonly ProcessRunResult DeviceError =
        new(1, "DiskPart has encountered an error: The device is not ready.", string.Empty, false);

    [Fact]
    public async Task VolumesThatMountLateDoNotFailTheFormat()
    {
        var rig = new WipeRig();
        rig.OnClean = _ =>
        {
            rig.ShowAfterReads(rig.Layout("S:\\", "W:\\", "R:\\"), staleReads: 4, stale: rig.Layout("S:\\"));
            return Success;
        };

        var result = await rig.RunAsync();

        Assert.True(result.IsSuccess, result.Message);
    }

    [Fact]
    public async Task MissingEfiVolumeFailsBeforeApplyingTheImage()
    {
        var rig = new WipeRig();
        rig.OnClean = _ =>
        {
            rig.Current = rig.Layout("W:\\", "R:\\");
            return Success;
        };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.False(rig.ImageApplied);
        Assert.Equal(WinPePartitionStepKind.CleanAndCreateOsLayout, result.Value!.FailedStep);
        Assert.Contains("S:\\", result.Value.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiskpartFailureReportsTheToolOutput()
    {
        var rig = new WipeRig { OnClean = _ => DeviceError };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Contains("The device is not ready.", result.Value!.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransientDiskpartFailureRestartsTheCleanScript()
    {
        var rig = new WipeRig();
        rig.OnClean = attempt =>
        {
            if (attempt < 3)
                return DeviceError;

            rig.Current = rig.Layout("S:\\", "W:\\", "R:\\");
            return Success;
        };

        var result = await rig.RunAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(3, rig.CleanCount);
        Assert.Contains(result.Value!.Logs, l => l.Level == "WARN" && l.Message.Contains("2/3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PersistentDiskpartFailureStopsAfterThreeAttempts()
    {
        var rig = new WipeRig { OnClean = _ => DeviceError };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(3, rig.CleanCount);
    }

    [Fact]
    public async Task CleanIsNotRepeatedWhenTheDiskNumberNowBelongsToAnotherDisk()
    {
        var rig = new WipeRig();
        rig.OnClean = _ =>
        {
            rig.Current = rig.OtherDisk();
            return DeviceError;
        };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(1, rig.CleanCount);
        Assert.Contains("número de série", result.Value!.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiskpartTimeoutIsNotRepeated()
    {
        var rig = new WipeRig { OnClean = _ => new ProcessRunResult(-1, string.Empty, string.Empty, true) };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(1, rig.CleanCount);
    }

    [Fact]
    public async Task ResumeCreatesTheLayoutWhenOnlyTheStagePartitionIsLeft()
    {
        // Queda de energia depois de apagar as partições antigas e antes de criar as novas.
        var rig = new ResumeRig([]);

        var result = await rig.RunAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(0, rig.DeleteCount);
        Assert.True(rig.ImageApplied);
        Assert.Equal(WinPeDiskExecutionState.Finalized, result.Value!.FinalOsDiskState);
    }

    [Fact]
    public async Task DiscardedStagePartitionReportsTheReason()
    {
        var detector = new WinPeStageRecoveryDetector(new WinPePartitionPlannerTests.FakePartitionFileSystem());

        var result = await detector.DetectAsync(
            MakeDisk(0),
            [new WinPeExistingPartitionInfo(PartStageId, 5 * GiB, "T:\\", "NTFS", "WP_STAGE")],
            Guid.NewGuid());

        Assert.True(result.IsSuccess, result.Message);
        Assert.Null(result.Value);
        Assert.Contains("stage-state.json não existe", result.Message);
    }

    [Fact]
    public async Task ResumeStillDeletesTheOldPartitionsWhenTheyExist()
    {
        var rig = new ResumeRig(InitialOsPartitions());

        var result = await rig.RunAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(1, rig.DeleteCount);
    }

    [Fact]
    public async Task NothingIsErasedWhenTheLayoutDoesNotFitBeforeTheStagePartition()
    {
        var rig = new ResumeRig(InitialOsPartitions(), stageOffsetBytes: 10 * GiB);

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(0, rig.DeleteCount);
        Assert.Equal(WinPeDiskExecutionState.Intact, result.Value!.FinalOsDiskState);
        Assert.Contains("antes de WP_STAGE", result.Value.FailureReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(60, true)]
    public void ShrinkIsPlannedOnlyWhenTheNewLayoutFitsBeforeTheStagePartition(int windowsSizeGb, bool accepted)
    {
        var disk = MakeDisk(
            0,
            volumeRoots: ["C:\\"],
            partitions: 1,
            partitionEntries: [new(1, PartWinId, Guid.Empty, 1 * MiB, windowsSizeGb * GiB, "C:\\")]);

        var plan = PlanSingleDisk(
            disk,
            MakeConfig(),
            new WinPeExistingPartitionInfo(
                PartWinId, windowsSizeGb * GiB, "C:\\", "NTFS", "Windows", MaxShrinkableMb: 15000, AvailableFreeBytes: 15 * GiB));

        Assert.Equal(accepted, plan.IsSuccess);
        if (!accepted)
            Assert.Contains("antes de WP_STAGE", plan.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4096, 200, 300)]
    [InlineData(4096, 500, 500)]
    [InlineData(512, 200, 200)]
    public void EfiPartitionRespectsTheMinimumOf4KnDisks(int bytesPerSector, int configuredMb, int expectedMb)
    {
        var config = MakeConfig(strategy: WinPeDownloadStrategy.WipeThenDownload);
        config = config with { Disk = config.Disk with { SystemPartitionMb = configuredMb } };

        var plan = PlanSingleDisk(MakeDisk(0) with { BytesPerSector = bytesPerSector }, config);

        Assert.True(plan.IsSuccess, plan.Message);
        Assert.Equal(expectedMb, plan.Value!.Steps.Single(s => s.Kind == WinPePartitionStepKind.CleanAndCreateOsLayout).SystemPartitionMb);
        Assert.Equal(expectedMb != configuredMb, plan.Value.Warnings.Any(w => w.Contains("setores de 4 KB", StringComparison.Ordinal)));
    }

    private static OperationResult<WinPePartitionPlan> PlanSingleDisk(
        WinPeDiskInfo disk,
        WinPeAutonomousConfig config,
        params WinPeExistingPartitionInfo[] partitions)
    {
        var snapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [disk],
            [new WinPeVolumeInfo("M:\\", []), .. disk.VolumeRoots.Select(r => new WinPeVolumeInfo(r, [0]))]);
        var selection = new WinPeDiskSelectionContext("M:\\");
        return WinPePartitionPlanner.Plan(
            snapshot,
            WinPeDiskSelector.Select(snapshot, config.Disk, selection).Value!,
            config,
            new WinPePartitionPlanningContext(
                SelectionContext: selection,
                NetworkVerified: true,
                DownloadImage: MakeImage(),
                OsDiskExistingPartitions: partitions));
    }

    [Theory]
    [InlineData(false, WinPeDiskExecutionState.Intact)]
    [InlineData(true, WinPeDiskExecutionState.PartitionsWipedStagePreserved)]
    public async Task FailedDeletionReportsWhetherTheDiskWasActuallyErased(bool erased, WinPeDiskExecutionState expected)
    {
        var rig = new ResumeRig(InitialOsPartitions());
        var delete = rig.OnDelete;
        rig.OnDelete = () =>
        {
            if (erased)
                delete();
            return OperationResult.Fail(OperationErrorCode.Unknown, "Falha em FSCTL_LOCK_VOLUME.");
        };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Value!.FinalOsDiskState);
    }

    [Theory]
    [InlineData(true, "Recovery não terminou")]
    [InlineData(false, "WP_STAGE não foi removida")]
    public async Task FailureAfterWindowsIsAppliedBecomesAWarning(bool stageRemoved, string expectedWarning)
    {
        var rig = new ResumeRig(InitialOsPartitions());
        rig.OnFinalize = () =>
        {
            if (stageRemoved)
                rig.RemoveStage();
            return DeviceError;
        };

        var result = await rig.RunAsync();

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(!stageRemoved, result.Value!.StagePreserved);
        Assert.Contains(expectedWarning, result.Value.FinalizeWarning, StringComparison.Ordinal);
        Assert.Contains("The device is not ready.", result.Value.FinalizeWarning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FinalizeStillFailsWhenTheWindowsVolumeIsGone()
    {
        var rig = new ResumeRig(InitialOsPartitions());
        var delete = rig.OnDelete;
        rig.OnFinalize = () =>
        {
            delete();
            return DeviceError;
        };

        var result = await rig.RunAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(WinPePartitionStepKind.FinalizeRemoveStageAndExtend, result.Value!.FailedStep);
    }

    /// <summary>Disco simulado para a estratégia que limpa o disco e depois baixa a imagem.</summary>
    private sealed class WipeRig
    {
        private readonly WinPeDiskInfo _disk;
        private readonly WinPeDiskProbeSnapshot _initial;
        private WinPeDiskProbeSnapshot? _stale;
        private int _staleReads;

        public WipeRig()
        {
            _disk = MakeDisk(0);
            _initial = new WinPeDiskProbeSnapshot(WinPeFirmwareType.Uefi, null, [_disk], [new WinPeVolumeInfo("M:\\", [])]);
            Current = _initial;
        }

        public WinPeDiskProbeSnapshot Current { get; set; }

        /// <summary>Recebe o número da tentativa, a partir de 1.</summary>
        public Func<int, ProcessRunResult> OnClean { get; set; } = _ => Success;

        public int CleanCount { get; private set; }

        public bool ImageApplied { get; private set; }

        public WinPeDiskProbeSnapshot Layout(params string[] roots) =>
            new(
                WinPeFirmwareType.Uefi,
                null,
                [_disk with { PartitionCount = 4, VolumeRoots = roots }],
                [new WinPeVolumeInfo("M:\\", []), .. roots.Select(r => new WinPeVolumeInfo(r, [0]))]);

        public WinPeDiskProbeSnapshot OtherDisk() =>
            _initial with { Disks = [_disk with { SerialNumber = "OUTRO" }] };

        public void ShowAfterReads(WinPeDiskProbeSnapshot final, int staleReads, WinPeDiskProbeSnapshot stale)
        {
            Current = final;
            _stale = stale;
            _staleReads = staleReads;
        }

        public Task<OperationResult<WinPePartitionExecutionResult>> RunAsync()
        {
            var config = MakeConfig(strategy: WinPeDownloadStrategy.WipeThenDownload);
            var selection = new WinPeDiskSelectionContext("M:\\");
            var plan = WinPePartitionPlanner.Plan(
                _initial,
                WinPeDiskSelector.Select(_initial, config.Disk, selection).Value!,
                config,
                new WinPePartitionPlanningContext(SelectionContext: selection, NetworkVerified: true, DownloadImage: MakeImage())).Value!;

            var executor = new WinPePartitionExecutor(
                new FakeProcessRunner((_, _) => OnClean(++CleanCount)),
                new FakeDiskProbe(() => _staleReads-- > 0 ? _stale! : Current),
                new WinPePartitionPlannerTests.FakePartitionFileSystem(),
                new FakeCountdownGuard(() => OperationResult.Ok()),
                new FakeImageApplier(_ =>
                {
                    ImageApplied = true;
                    return OperationResult.Ok();
                }),
                new FakeDownloader((image, directory) => OperationResults.Ok(Path.Combine(directory, image.FileName))),
                scriptTempDirectory: @"X:\Temp",
                settleDelay: TimeSpan.Zero);

            return executor.ExecuteAsync(plan, config);
        }
    }

    /// <summary>Disco simulado para a retomada a partir de uma WP_STAGE já validada.</summary>
    private sealed class ResumeRig
    {
        private static readonly IReadOnlyList<WinPeDiskPartitionEntry> OsPartitions =
        [
            new(1, NewEfiId, Guid.Empty, 1 * MiB, 300 * MiB, "S:\\"),
            new(2, NewMsrId, Guid.Empty, 301 * MiB, 16 * MiB),
            new(3, NewWinId, Guid.Empty, 317 * MiB, 190 * GiB, "W:\\"),
        ];

        private readonly WinPeDiskPartitionEntry _stage;
        private readonly WinPeDiskProbeSnapshot _initial;

        public ResumeRig(IReadOnlyList<WinPeDiskPartitionEntry> oldPartitions, long stageOffsetBytes = 200 * GiB)
        {
            _stage = new(9, PartStageId, Guid.Empty, stageOffsetBytes, 5 * GiB, "T:\\");
            _initial = Snapshot([.. oldPartitions, _stage]);
            Current = _initial;
            OnFinalize = () =>
            {
                Current = Snapshot([.. OsPartitions, new(4, NewRecId, Guid.Empty, 251 * GiB, 1000 * MiB, "R:\\")]);
                return Success;
            };
            OnDelete = () =>
            {
                Current = Snapshot([_stage]);
                return OperationResult.Ok();
            };
        }

        public WinPeDiskProbeSnapshot Current { get; set; }

        public Func<OperationResult> OnDelete { get; set; }

        public Func<ProcessRunResult> OnFinalize { get; set; }

        public int DeleteCount { get; private set; }

        public bool ImageApplied { get; private set; }

        public void RemoveStage() => Current = Snapshot(OsPartitions);

        public Task<OperationResult<WinPePartitionExecutionResult>> RunAsync()
        {
            var config = MakeConfig();
            var image = MakeImage();
            var selection = new WinPeDiskSelectionContext("M:\\");
            var disk = _initial.Disks[0];
            var state = new WinPeStageState
            {
                SchemaVersion = WinPeStageState.CurrentSchemaVersion,
                MediaId = config.MediaId,
                EsdFileName = image.FileName,
                Hash = image.Hash,
                SizeBytes = image.SizeBytes,
                TargetDiskNumber = 0,
                TargetDiskSerial = disk.SerialNumber,
                TargetDiskModel = disk.Model,
                StagePartitionId = PartStageId,
                CreatedAtUtc = "2026-01-01T00:00:00Z",
            };
            var plan = WinPePartitionPlanner.Plan(
                _initial,
                WinPeDiskSelector.Select(_initial, config.Disk, selection).Value!,
                config,
                new WinPePartitionPlanningContext(
                    SelectionContext: selection,
                    OsDiskExistingPartitions: [.. disk.Partitions!.Select(p => new WinPeExistingPartitionInfo(p.PartitionId, p.LengthBytes, p.VolumeRoot))],
                    StageRecovery: new WinPeStageRecoveryInfo(0, PartStageId, 'T', "T:\\_WinProvisionStage", "T:\\_WinProvisionStage\\install.esd", state)));
            Assert.True(plan.IsSuccess, plan.Message);

            var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
            var executor = new WinPePartitionExecutor(
                new FakeProcessRunner((options, _) =>
                {
                    if (fs.ReadAllText(options.Arguments[1])!.Contains("DELETE PARTITION", StringComparison.Ordinal))
                        return OnFinalize();

                    Current = Snapshot([.. OsPartitions, _stage]);
                    return Success;
                }),
                new FakeDiskProbe(() => Current),
                fs,
                new FakeCountdownGuard(() => OperationResult.Ok()),
                new FakeImageApplier(_ =>
                {
                    ImageApplied = true;
                    return OperationResult.Ok();
                }),
                gptLayoutEditor: new FakeGptLayoutEditor(_ =>
                {
                    DeleteCount++;
                    return OnDelete();
                }),
                scriptTempDirectory: @"X:\Temp",
                settleDelay: TimeSpan.Zero);

            return executor.ExecuteAsync(plan.Value!, config);
        }

        private static WinPeDiskProbeSnapshot Snapshot(IReadOnlyList<WinPeDiskPartitionEntry> partitions)
        {
            string[] roots = [.. partitions.Where(p => p.VolumeRoot is not null).Select(p => p.VolumeRoot!)];
            return new WinPeDiskProbeSnapshot(
                WinPeFirmwareType.Uefi,
                null,
                [MakeDisk(0, partitions: partitions.Count, volumeRoots: roots, partitionEntries: partitions)],
                [new WinPeVolumeInfo("M:\\", []), .. roots.Select(r => new WinPeVolumeInfo(r, [0]))]);
        }
    }
}
