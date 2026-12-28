using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Disk;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeOsPartitionCollectorTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private const long MiB = WinPePartitionPlanner.BytesPerMiB;
    private static readonly Guid EfiId = Guid.Parse("00000001-0000-0000-0000-000000000001");
    private static readonly Guid WinId = Guid.Parse("00000003-0000-0000-0000-000000000003");
    private static readonly Guid RecId = Guid.Parse("00000004-0000-0000-0000-000000000004");

    [Fact]
    public async Task CollectsLabelLetterNtfsFreeSpaceShrinkQueryMaxAndBitLocker()
    {
        var osDisk = new WinPeDiskInfo(
            DiskNumber: 0,
            Model: "NVMe Test",
            SerialNumber: "SER-0",
            SizeBytes: 256 * GiB,
            BusType: WinPeStorageBusType.Nvme,
            IsRemovableMedia: false,
            IncursSeekPenalty: false,
            TrimEnabled: true,
            IsReadOnly: false,
            IsOffline: false,
            PartitionStyle: WinPeDiskPartitionStyle.Gpt,
            PartitionCount: 3,
            VolumeRoots: ["C:\\"],
            Partitions:
            [
                new WinPeDiskPartitionEntry(1, EfiId, Guid.Empty, 1 * MiB, 300 * MiB),
                new WinPeDiskPartitionEntry(2, WinId, Guid.Empty, 301 * MiB, 200 * GiB, "C:\\"),
                new WinPeDiskPartitionEntry(3, RecId, Guid.Empty, 201 * GiB, 1000 * MiB),
            ]);

        var fs = new WinPePartitionPlannerTests.FakePartitionFileSystem();
        var reader = new FakeVolumeMetadataReader(
            volumes: new Dictionary<string, WinPeMountedVolumeMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["C:\\"] = new(IsReady: true, FileSystem: "NTFS", VolumeLabel: "Windows", AvailableFreeBytes: 85 * GiB),
            },
            vbrBitLocker: new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["C:\\"] = false },
            existingFiles: [@"X:\manage-bde.exe"]);

        string? capturedScriptPath = null;
        var runner = new FakeProcessRunner(options =>
        {
            if (options.FileName.EndsWith("manage-bde.exe", StringComparison.OrdinalIgnoreCase))
                return new ProcessRunResult(0, "Protection Status: Protection Off\nPercentage Encrypted: 0.0%", string.Empty, false);

            if (options.FileName.EndsWith("diskpart.exe", StringComparison.OrdinalIgnoreCase))
            {
                capturedScriptPath = options.Arguments[1];
                var script = fs.ReadAllText(capturedScriptPath)!;
                Assert.Contains("SELECT VOLUME C", script, StringComparison.Ordinal);
                Assert.Contains("SHRINK QUERYMAX", script, StringComparison.Ordinal);
                return new ProcessRunResult(0, "The maximum number of reclaimable bytes is: 42000 MB", string.Empty, false);
            }

            return new ProcessRunResult(1, string.Empty, "unexpected", false);
        });

        var collector = new WinPeOsPartitionCollector(
            runner,
            fs,
            reader,
            diskpartPath: @"X:\diskpart.exe",
            manageBdePath: @"X:\manage-bde.exe",
            scriptTempDirectory: @"X:\Temp");

        var result = await collector.CollectAsync(osDisk);

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(result.Value!.HasBitLockerOnOsDisk);
        Assert.Equal(3, result.Value.Partitions.Count);

        var win = result.Value.Partitions.Single(p => p.PartitionId == WinId);
        Assert.Equal("C:\\", win.VolumeRoot);
        Assert.True(win.IsNtfs);
        Assert.Equal("Windows", win.VolumeLabel);
        Assert.Equal(85 * GiB, win.AvailableFreeBytes);
        Assert.Equal(42000, win.MaxShrinkableMb);
        Assert.False(win.HasBitLocker);

        Assert.NotNull(capturedScriptPath);
        Assert.False(fs.FileExists(capturedScriptPath!));
    }

    [Fact]
    public async Task DetectsBitLockerViaVbrSignatureEvenWithoutManageBdeAndSkipsShrink()
    {
        var osDisk = new WinPeDiskInfo(
            DiskNumber: 0,
            Model: "NVMe Encrypted",
            SerialNumber: "SER-ENC",
            SizeBytes: 256 * GiB,
            BusType: WinPeStorageBusType.Nvme,
            IsRemovableMedia: false,
            IncursSeekPenalty: false,
            TrimEnabled: true,
            IsReadOnly: false,
            IsOffline: false,
            PartitionStyle: WinPeDiskPartitionStyle.Gpt,
            PartitionCount: 1,
            VolumeRoots: ["C:\\"],
            Partitions: [new WinPeDiskPartitionEntry(1, WinId, Guid.Empty, 1 * MiB, 200 * GiB, "C:\\")]);

        var reader = new FakeVolumeMetadataReader(
            volumes: new Dictionary<string, WinPeMountedVolumeMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["C:\\"] = new(IsReady: true, FileSystem: "NTFS", VolumeLabel: "Windows", AvailableFreeBytes: 80 * GiB),
            },
            vbrBitLocker: new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["C:\\"] = true },
            existingFiles: []);

        var diskpartCalled = false;
        var runner = new FakeProcessRunner(_ =>
        {
            diskpartCalled = true;
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var collector = new WinPeOsPartitionCollector(
            runner,
            new WinPePartitionPlannerTests.FakePartitionFileSystem(),
            reader,
            diskpartPath: @"X:\diskpart.exe",
            manageBdePath: @"X:\manage-bde.exe");

        var result = await collector.CollectAsync(osDisk);

        Assert.True(result.IsSuccess, result.Message);
        Assert.True(result.Value!.HasBitLockerOnOsDisk);
        Assert.True(result.Value.Partitions[0].HasBitLocker);
        Assert.Null(result.Value.Partitions[0].MaxShrinkableMb);
        Assert.False(diskpartCalled);

        // Valida o parser de assinatura VBR real.
        var sector = new byte[512];
        "-FVE-FS-"u8.CopyTo(sector.AsSpan(3));
        Assert.True(RealWinPeVolumeMetadataReader.HasBitLockerSignatureInBootSector(sector));
        Assert.False(RealWinPeVolumeMetadataReader.HasBitLockerSignatureInBootSector(new byte[512]));
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, ProcessRunResult> handler) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handler(options));
        }
    }

    private sealed class FakeVolumeMetadataReader(
        Dictionary<string, WinPeMountedVolumeMetadata> volumes,
        Dictionary<string, bool> vbrBitLocker,
        IEnumerable<string> existingFiles) : IWinPeVolumeMetadataReader
    {
        private readonly HashSet<string> _files = new(existingFiles, StringComparer.OrdinalIgnoreCase);

        public WinPeMountedVolumeMetadata? ReadVolume(string volumeRoot) =>
            volumes.TryGetValue(volumeRoot, out var meta) ? meta : null;

        public bool? HasBitLockerVbrSignature(string volumeRoot) =>
            vbrBitLocker.TryGetValue(volumeRoot, out var val) ? val : null;

        public bool FileExists(string path) => _files.Contains(path);
    }
}
