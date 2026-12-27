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
}
