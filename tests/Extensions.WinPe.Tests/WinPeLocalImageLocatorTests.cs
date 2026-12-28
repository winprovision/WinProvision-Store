using System.Security.Cryptography;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Network;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeLocalImageLocatorTests
{
    [Fact]
    public async Task LocatesInstallWimAndInstallEsdInConfiguredSearchDirs()
    {
        var wimFs = new FakeFileSystem();
        wimFs.AddFile(@"D:\sources\install.wim", [1, 2, 3, 4]);

        var wimResult = await new WinPeLocalImageLocator(wimFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] });

        Assert.True(wimResult.IsSuccess, wimResult.Message);
        Assert.Equal(WinPeLocalImageFormat.Wim, wimResult.Value!.Format);
        Assert.Equal(@"D:\sources\install.wim", wimResult.Value.ImagePath);
        Assert.Equal(4, wimResult.Value.SizeBytes);

        var esdFs = new FakeFileSystem();
        esdFs.AddFile(@"E:\WinProvision\Images\install.esd", [5, 6, 7, 8, 9]);

        var esdResult = await new WinPeLocalImageLocator(esdFs)
            .LocateAsync(["E:\\"], new WinPeLocalImageConfig { SearchDirs = [@"WinProvision\Images"] });

        Assert.True(esdResult.IsSuccess, esdResult.Message);
        Assert.Equal(WinPeLocalImageFormat.Esd, esdResult.Value!.Format);
        Assert.Equal(5, esdResult.Value.SizeBytes);
    }

    [Fact]
    public async Task LocatesCompleteSwmSequenceAndRejectsIncompleteOrInvalidParts()
    {
        var completeFs = new FakeFileSystem();
        completeFs.AddFile(@"D:\sources\install.swm", [1, 2]);
        completeFs.AddFile(@"D:\sources\install2.swm", [3, 4, 5]);
        completeFs.AddFile(@"D:\sources\install3.swm", [6]);

        var ok = await new WinPeLocalImageLocator(completeFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] });

        Assert.True(ok.IsSuccess, ok.Message);
        Assert.Equal(WinPeLocalImageFormat.Swm, ok.Value!.Format);
        Assert.Equal(6, ok.Value.SizeBytes);
        Assert.Equal(
            [@"D:\sources\install.swm", @"D:\sources\install2.swm", @"D:\sources\install3.swm"],
            ok.Value.SplitPartPaths);

        // Apenas parte 1 (falta install2.swm).
        var singleSwmFs = new FakeFileSystem();
        singleSwmFs.AddFile(@"D:\sources\install.swm", [1, 2]);
        Assert.False((await new WinPeLocalImageLocator(singleSwmFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] })).IsSuccess);

        // Lacuna (falta install2.swm, existe install3.swm).
        var gapFs = new FakeFileSystem();
        gapFs.AddFile(@"D:\sources\install.swm", [1, 2]);
        gapFs.AddFile(@"D:\sources\install3.swm", [3, 4]);
        Assert.False((await new WinPeLocalImageLocator(gapFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] })).IsSuccess);

        // Zero à esquerda (install02.swm).
        var leadingZeroFs = new FakeFileSystem();
        leadingZeroFs.AddFile(@"D:\sources\install.swm", [1, 2]);
        leadingZeroFs.AddFile(@"D:\sources\install02.swm", [3, 4]);
        Assert.False((await new WinPeLocalImageLocator(leadingZeroFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] })).IsSuccess);

        // Parte vazia (0 bytes).
        var emptyPartFs = new FakeFileSystem();
        emptyPartFs.AddFile(@"D:\sources\install.swm", [1, 2]);
        emptyPartFs.AddFile(@"D:\sources\install2.swm", []);
        Assert.False((await new WinPeLocalImageLocator(emptyPartFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] })).IsSuccess);
    }

    [Fact]
    public async Task AbortsOnMultipleDistinctMatchesAndDeduplicatesRepeatedSearchDirs()
    {
        var multipleFs = new FakeFileSystem();
        multipleFs.AddFile(@"D:\sources\install.wim", [1, 2]);
        multipleFs.AddFile(@"E:\sources\install.esd", [3, 4]);

        var ambiguous = await new WinPeLocalImageLocator(multipleFs)
            .LocateAsync(["D:\\", "E:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"] });
        Assert.Equal(OperationErrorCode.InvalidArgument, ambiguous.ErrorCode);

        var dedupFs = new FakeFileSystem();
        dedupFs.AddFile(@"D:\sources\install.esd", [1, 2, 3]);

        var single = await new WinPeLocalImageLocator(dedupFs)
            .LocateAsync(["D:\\", "d:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources", "SOURCES"] });
        Assert.True(single.IsSuccess, single.Message);
    }

    [Fact]
    public async Task RespectsFileNameAndRejectsUnsafeFileName()
    {
        var fs = new FakeFileSystem();
        fs.AddFile(@"D:\sources\install.esd", [1, 2]);
        fs.AddFile(@"D:\sources\custom.wim", [3, 4, 5]);

        var match = await new WinPeLocalImageLocator(fs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { FileName = "custom.wim", SearchDirs = ["sources"] });

        Assert.True(match.IsSuccess, match.Message);
        Assert.Equal(@"D:\sources\custom.wim", match.Value!.ImagePath);

        var unsafeName = await new WinPeLocalImageLocator(fs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { FileName = @"..\custom.wim", SearchDirs = ["sources"] });
        Assert.Equal(OperationErrorCode.InvalidArgument, unsafeName.ErrorCode);
    }

    [Fact]
    public async Task ValidatesExpectedSha256AndRejectsMismatchOrSwm()
    {
        byte[] payload = [10, 20, 30, 40];
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var fs = new FakeFileSystem();
        fs.AddFile(@"D:\sources\install.esd", payload);

        var ok = await new WinPeLocalImageLocator(fs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"], ExpectedSha256 = sha256 });
        Assert.True(ok.IsSuccess, ok.Message);
        Assert.Equal(sha256, ok.Value!.Sha256);

        var mismatch = await new WinPeLocalImageLocator(fs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"], ExpectedSha256 = new string('0', 64) });
        Assert.Equal(OperationErrorCode.HashMismatch, mismatch.ErrorCode);

        var swmFs = new FakeFileSystem();
        swmFs.AddFile(@"D:\sources\install.swm", payload);
        swmFs.AddFile(@"D:\sources\install2.swm", payload);

        var swmWithHash = await new WinPeLocalImageLocator(swmFs)
            .LocateAsync(["D:\\"], new WinPeLocalImageConfig { SearchDirs = ["sources"], ExpectedSha256 = sha256 });
        Assert.Equal(OperationErrorCode.InvalidArgument, swmWithHash.ErrorCode);
    }

    [Fact]
    public void GetNonTargetVolumeRootsExcludesTargetDisksAndRamdiskAndKeepsIsoVolume()
    {
        var osDisk = new WinPeDiskInfo(0, "NVMe", "S0", 512L * WinPeDiskSelector.BytesPerGiB, WinPeStorageBusType.Nvme, false, false, true, false, false, WinPeDiskPartitionStyle.Gpt, 1, ["C:\\"]);
        var dataDisk = new WinPeDiskInfo(1, "SATA", "S1", 1000L * WinPeDiskSelector.BytesPerGiB, WinPeStorageBusType.Sata, false, true, false, false, false, WinPeDiskPartitionStyle.Gpt, 1, ["D:\\"]);
        var snapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            BootRamdiskSourceDrive: null,
            Disks: [osDisk, dataDisk],
            Volumes:
            [
                new WinPeVolumeInfo("X:\\", []),
                new WinPeVolumeInfo("C:\\", [0]),
                new WinPeVolumeInfo("D:\\", [1]),
                new WinPeVolumeInfo("E:\\", []), // ISO em CD-ROM virtual
            ]);

        var selection = WinPeDiskSelector.Select(snapshot, new WinPeDiskConfig(), new WinPeDiskSelectionContext(ConfigMediaRoot: "E:\\"));
        Assert.True(selection.IsSuccess, selection.Message);

        var roots = WinPeLocalImageLocator.GetNonTargetVolumeRoots(snapshot, selection.Value!);
        Assert.Equal(["D:\\", "E:\\"], roots);
    }

    private sealed class FakeFileSystem : IWinPeLocalImageFileSystem
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, byte[] content)
        {
            var full = Path.GetFullPath(path);
            _files[full] = content;
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public bool DirectoryExists(string path) => _dirs.Contains(Path.GetFullPath(path));
        public bool FileExists(string path) => _files.ContainsKey(Path.GetFullPath(path));

        public IReadOnlyList<string> EnumerateFiles(string directoryPath)
        {
            var fullDir = Path.GetFullPath(directoryPath);
            return _files.Keys
                .Where(k => string.Equals(Path.GetDirectoryName(k), fullDir, StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public long GetFileLength(string path) => _files[Path.GetFullPath(path)].Length;
        public Stream OpenRead(string path) => new MemoryStream(_files[Path.GetFullPath(path)], writable: false);
    }
}
