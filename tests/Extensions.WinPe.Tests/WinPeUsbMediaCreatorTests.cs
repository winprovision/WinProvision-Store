using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeUsbMediaCreatorTests
{
    private const long GiB = 1024L * 1024L * 1024L;
    private const long MiB = 1024L * 1024L;
    private const string KitsRoot = @"C:\ADK";
    private const string AdkMediaDir = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media";
    private const string BuiltBootWim = @"C:\Work\boot.wim";
    private const string MediaDir = @"C:\Staging\WinPeMedia";

    private const string ValidAnswerXml =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" />
          </settings>
        </unattend>
        """;

    [Theory]
    [InlineData(WinPeStorageBusType.Nvme, false)]
    [InlineData(WinPeStorageBusType.Sata, false)]
    [InlineData(WinPeStorageBusType.Sd, true)]
    [InlineData(WinPeStorageBusType.Mmc, true)]
    [InlineData(WinPeStorageBusType.Virtual, true)]
    [InlineData(WinPeStorageBusType.FileBackedVirtual, true)]
    [InlineData(WinPeStorageBusType.Scsi, true)]
    [InlineData(WinPeStorageBusType.Unknown, true)]
    public async Task ListCandidatesAsync_NonUsbBus_IsAlwaysRejectedEvenWhenRemovable(
        WinPeStorageBusType busType,
        bool isRemovable)
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks: [MakeDisk(1, bus: busType, isRemovable: isRemovable, sizeBytes: 32 * GiB, volumeRoots: ["E:\\"])],
            extraVolumes: [new WinPeVolumeInfo("E:\\", [1])]);

        var creator = CreateCreator(snapshot);
        var result = await creator.ListCandidatesAsync();

        Assert.True(result.IsSuccess, result.Message);
        var candidate = Assert.Single(result.Value!, c => c.DiskNumber == 1);
        Assert.False(candidate.IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.NonUsbBus, candidate.RejectionReasons);
        Assert.False(string.IsNullOrWhiteSpace(candidate.RejectionReason));
    }

    [Fact]
    public async Task ListCandidatesAsync_DiskWithProbeError_IsRejected()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks: [MakeUsbDisk(1, probeError: "DriveGeometryEx falhou (Win32 5)")]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        var candidate = Assert.Single(result.Value!, c => c.DiskNumber == 1);
        Assert.False(candidate.IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ProbeError, candidate.RejectionReasons);
    }

    [Fact]
    public async Task ListCandidatesAsync_VolumeProbeError_RejectsAllDisks()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks: [MakeUsbDisk(1, volumeRoots: ["E:\\"])],
            extraVolumes:
            [
                new WinPeVolumeInfo("E:\\", [1]),
                new WinPeVolumeInfo("F:\\", [], ProbeError: "IOCTL falhou (Win32 5)"),
            ]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        Assert.All(result.Value!, c =>
        {
            Assert.False(c.IsEligible);
            Assert.Contains(WinPeUsbRejectionReason.VolumeProbeError, c.RejectionReasons);
        });
    }

    [Fact]
    public async Task ListCandidatesAsync_DuplicateDiskNumber_RejectsAllDisks()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks: [MakeUsbDisk(1), MakeUsbDisk(1)]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        Assert.All(result.Value!, c =>
        {
            Assert.False(c.IsEligible);
            Assert.Contains(WinPeUsbRejectionReason.AmbiguousDiskInventory, c.RejectionReasons);
        });
    }

    [Fact]
    public async Task ListCandidatesAsync_SystemDiskNotIdentified_RejectsAllDisks()
    {
        var snapshot = new WinPeDiskProbeSnapshot(
            WinPeFirmwareType.Uefi,
            null,
            [MakeUsbDisk(1, volumeRoots: ["E:\\"])],
            [new WinPeVolumeInfo("E:\\", [1])]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        Assert.All(result.Value!, c =>
        {
            Assert.False(c.IsEligible);
            Assert.Contains(WinPeUsbRejectionReason.SystemDiskNotIdentified, c.RejectionReasons);
        });
    }

    [Fact]
    public async Task ListCandidatesAsync_SystemBootPartitionNotIdentified_RejectsAllDisks()
    {
        var snapshot = CreateBaseSnapshot(extraDisks: [MakeUsbDisk(1, volumeRoots: ["E:\\"])],
            extraVolumes: [new WinPeVolumeInfo("E:\\", [1])]);
        var host = new FakeHostContext
        {
            BootProbeResult = new WinPeSystemBootProbeResult(false, new HashSet<int>(), "SystemPartition ausente"),
        };

        var result = await CreateCreator(snapshot, host: host).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        Assert.All(result.Value!, c =>
        {
            Assert.False(c.IsEligible);
            Assert.Contains(WinPeUsbRejectionReason.SystemBootPartitionNotIdentified, c.RejectionReasons);
        });
    }

    [Fact]
    public async Task ListCandidatesAsync_OfflineAndReadOnly_AreRejected()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks:
            [
                MakeUsbDisk(1, isOffline: true),
                MakeUsbDisk(2, isReadOnly: true),
            ]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        var d1 = Assert.Single(result.Value!, c => c.DiskNumber == 1);
        var d2 = Assert.Single(result.Value!, c => c.DiskNumber == 2);
        Assert.False(d1.IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.Offline, d1.RejectionReasons);
        Assert.False(d2.IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ReadOnly, d2.RejectionReasons);
    }

    [Fact]
    public async Task ListCandidatesAsync_UsbContainingWindowsOrSystemBootOrMediaOrExeOrTemp_AreRejected()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks:
            [
                MakeUsbDisk(1, volumeRoots: ["E:\\"]), // partição de boot/EFI separada
                MakeUsbDisk(2, volumeRoots: ["F:\\"]), // MediaDirectory
                MakeUsbDisk(3, volumeRoots: ["G:\\"]), // ExecutableDirectory
                MakeUsbDisk(4, volumeRoots: ["H:\\"]), // TempDirectory
                MakeUsbDisk(5, volumeRoots: ["I:\\"]), // elegível!
            ],
            extraVolumes:
            [
                new WinPeVolumeInfo("E:\\", [1]),
                new WinPeVolumeInfo("F:\\", [2]),
                new WinPeVolumeInfo("G:\\", [3]),
                new WinPeVolumeInfo("H:\\", [4]),
                new WinPeVolumeInfo("I:\\", [5]),
            ]);

        var host = new FakeHostContext
        {
            BootProbeResult = new WinPeSystemBootProbeResult(true, new HashSet<int> { 0, 1 }),
            ExecutableDirectory = @"G:\App\WinProvision",
            TempDirectory = @"H:\Temp",
        };

        var result = await CreateCreator(snapshot, host: host)
            .ListCandidatesAsync(allowLargeDisk: false, mediaDirectory: @"F:\Staging");

        Assert.True(result.IsSuccess);
        var byNum = result.Value!.ToDictionary(c => c.DiskNumber);

        Assert.False(byNum[0].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ContainsWindowsVolume, byNum[0].RejectionReasons);

        Assert.False(byNum[1].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ContainsSystemOrBootPartition, byNum[1].RejectionReasons);

        Assert.False(byNum[2].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ContainsMediaDirectory, byNum[2].RejectionReasons);

        Assert.False(byNum[3].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ContainsExecutableDirectory, byNum[3].RejectionReasons);

        Assert.False(byNum[4].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ContainsTempDirectory, byNum[4].RejectionReasons);

        Assert.True(byNum[5].IsEligible);
        Assert.Empty(byNum[5].RejectionReasons);
        Assert.Null(byNum[5].RejectionReason);
    }

    [Fact]
    public async Task ListCandidatesAsync_MultiDiskVolume_IsRejected()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks: [MakeUsbDisk(1, volumeRoots: ["E:\\"]), MakeUsbDisk(2, volumeRoots: ["E:\\"])],
            extraVolumes: [new WinPeVolumeInfo("E:\\", [1, 2])]);

        var result = await CreateCreator(snapshot).ListCandidatesAsync();

        Assert.True(result.IsSuccess);
        foreach (var diskNum in new[] { 1, 2 })
        {
            var c = Assert.Single(result.Value!, x => x.DiskNumber == diskNum);
            Assert.False(c.IsEligible);
            Assert.Contains(WinPeUsbRejectionReason.MultiDiskVolume, c.RejectionReasons);
        }
    }

    [Fact]
    public async Task ListCandidatesAsync_SizeLimits_Enforces8GBMin512GiBDefaultAnd2TiBHardMax()
    {
        var snapshot = CreateBaseSnapshot(
            extraDisks:
            [
                MakeUsbDisk(1, sizeBytes: 6 * GiB),                  // pendrive menor que 8 GB
                MakeUsbDisk(2, sizeBytes: 7_500_000_000),             // pendrive real de 8 GB (ok)
                MakeUsbDisk(3, sizeBytes: 512 * GiB),                // == 512 GiB (ok)
                MakeUsbDisk(4, sizeBytes: 1024 * GiB),               // 1 TiB (só com AllowLargeDisk)
                MakeUsbDisk(5, sizeBytes: (2048 * GiB) + 1),         // > 2 TiB (nunca elegível)
            ]);

        var creator = CreateCreator(snapshot);

        var defaultList = (await creator.ListCandidatesAsync(allowLargeDisk: false)).Value!.ToDictionary(c => c.DiskNumber);
        Assert.False(defaultList[1].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.TooSmall, defaultList[1].RejectionReasons);
        Assert.True(defaultList[2].IsEligible);
        Assert.True(defaultList[3].IsEligible);
        Assert.False(defaultList[4].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ExceedsDefaultSizeLimit, defaultList[4].RejectionReasons);
        Assert.False(defaultList[5].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ExceedsMbrLimit, defaultList[5].RejectionReasons);

        var largeList = (await creator.ListCandidatesAsync(allowLargeDisk: true)).Value!.ToDictionary(c => c.DiskNumber);
        Assert.False(largeList[1].IsEligible);
        Assert.True(largeList[4].IsEligible);
        Assert.False(largeList[5].IsEligible);
        Assert.Contains(WinPeUsbRejectionReason.ExceedsMbrLimit, largeList[5].RejectionReasons);
    }

    [Fact]
    public async Task CreateAsync_WhenNotElevated_ReturnsElevationRequiredWithoutRunningAnything()
    {
        var fs = await CreateStagedMediaAsync();
        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(
            CreateBaseSnapshot(extraDisks: [usb]),
            fs: fs,
            runner: runner,
            privilege: PrivilegeLevel.StandardUser);

        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_WhenConfirmEraseIsFalse_RefusesWithoutRunningDiskpart()
    {
        var fs = await CreateStagedMediaAsync();
        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [usb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(usb, confirmErase: false));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_WhenStagingMarkerMissing_RefusesWithoutRunningDiskpart()
    {
        var fs = await CreateStagedMediaAsync();
        fs.DeleteFile(Path.Combine(MediaDir, WinPeAutonomousMediaStager.MediaMarkerFileName));

        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [usb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_WhenBootFileIs4GiBOrLarger_RefusesBeforeDiskpart()
    {
        var fs = await CreateStagedMediaAsync();
        fs.FileLengthOverrides[Path.GetFullPath(Path.Combine(MediaDir, "sources", "boot.wim"))] = 4L * GiB;

        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [usb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_WhenBootSetExceedsFat32Partition_RefusesBeforeDiskpart()
    {
        var fs = await CreateStagedMediaAsync();
        fs.FileLengthOverrides[Path.GetFullPath(Path.Combine(MediaDir, "sources", "boot.wim"))] = 2000L * MiB;

        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [usb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_WhenDataDoesNotFitOnNtfsPartition_RefusesBeforeDiskpart()
    {
        var fs = await CreateStagedMediaAsync(includeLocalInstallEsd: true);
        // Pendrive de 8 GiB: FAT32 consome 2 GiB + margem 128 MiB -> sobram ~5,875 GiB.
        fs.FileLengthOverrides[Path.GetFullPath(Path.Combine(MediaDir, "sources", "install.esd"))] = 7L * GiB;

        var usb = MakeUsbDisk(1, sizeBytes: 8 * GiB);
        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [usb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Theory]
    [InlineData("OutroModelo", "SER-USB-1", 32L * GiB)]
    [InlineData("SanDisk Ultra", "SER-DIFERENTE", 32L * GiB)]
    [InlineData("SanDisk Ultra", "SER-USB-1", 64L * GiB)]
    public async Task CreateAsync_WhenDiskChangedBetweenSelectionAndErase_RunsNothing(
        string actualModel,
        string actualSerial,
        long actualSize)
    {
        var fs = await CreateStagedMediaAsync();
        var selectedUsb = MakeUsbDisk(1, model: "SanDisk Ultra", serial: "SER-USB-1", sizeBytes: 32 * GiB);
        var swappedUsb = MakeUsbDisk(1, model: actualModel, serial: actualSerial, sizeBytes: actualSize);

        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var creator = CreateCreator(CreateBaseSnapshot(extraDisks: [swappedUsb]), fs: fs, runner: runner);

        var result = await creator.CreateAsync(MakeRequest(selectedUsb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CreateAsync_FullFlow_RunsExactDiskpartScriptSplitsBootAndDataAndVerifiesHashes()
    {
        var fs = await CreateStagedMediaAsync(includeLocalInstallEsd: true);
        var usb = MakeUsbDisk(2, model: "Kingston DataTraveler", serial: "KT-9988", sizeBytes: 32 * GiB, volumeRoots: ["E:\\"]);

        var currentSnapshot = CreateBaseSnapshot(
            extraDisks: [usb],
            extraVolumes: [new WinPeVolumeInfo("E:\\", [2])]);

        // Ocupa Z e Y para testar escolha real de letras livres (deve escolher W e V, pulando X).
        var host = new FakeHostContext
        {
            OccupiedDriveLetters = new HashSet<char> { 'C', 'E', 'Z', 'Y' },
        };

        string? capturedScriptPath = null;
        string? capturedScript = null;

        var runner = new FakeProcessRunner((options, ct) =>
        {
            Assert.Null(options.StandardInput);
            Assert.True(options.CloseStandardInput);
            Assert.False(ct.CanBeCanceled);
            Assert.Equal(2, options.Arguments.Count);
            Assert.Equal("/s", options.Arguments[0]);

            capturedScriptPath = options.Arguments[1];
            Assert.True(fs.FileExists(capturedScriptPath));
            capturedScript = fs.ReadAllText(capturedScriptPath);

            // Simula o disco 2 após o diskpart com as duas letras atribuídas (W:\ e V:\).
            currentSnapshot = CreateBaseSnapshot(
                extraDisks:
                [
                    usb with
                    {
                        PartitionStyle = WinPeDiskPartitionStyle.Mbr,
                        PartitionCount = 2,
                        VolumeRoots = ["W:\\", "V:\\"],
                        Partitions =
                        [
                            new WinPeDiskPartitionEntry(1, Guid.Empty, Guid.Empty, 1 * MiB, 2048 * MiB, "W:\\"),
                            new WinPeDiskPartitionEntry(2, Guid.Empty, Guid.Empty, 2049 * MiB, 29 * GiB, "V:\\"),
                        ],
                    },
                ],
                extraVolumes:
                [
                    new WinPeVolumeInfo("W:\\", [2]),
                    new WinPeVolumeInfo("V:\\", [2]),
                ]);

            return new ProcessRunResult(0, "DiskPart succeeded.", string.Empty, false);
        });

        var creator = CreateCreator(() => currentSnapshot, fs: fs, host: host, runner: runner);
        var progress = new RecordingProgress();
        var result = await creator.CreateAsync(MakeRequest(usb), progress);

        Assert.True(result.IsSuccess, result.Message);
        var percentages = progress.Reported.Select(p => p.Percentage!.Value).ToList();
        Assert.Equal(percentages.Order(), percentages);
        Assert.Contains(progress.Reported, p => p.Message == "Copiando e verificando: sources/install.esd");
        Assert.NotNull(result.Value);
        Assert.Equal("W:\\", result.Value.Fat32VolumeRoot);
        Assert.Equal("V:\\", result.Value.NtfsVolumeRoot);

        // Script temporário apagado após execução:
        Assert.NotNull(capturedScriptPath);
        Assert.False(fs.FileExists(capturedScriptPath!));

        // Script diskpart exato:
        var expectedScript = string.Join("\r\n",
        [
            "select disk 2",
            "clean",
            "convert mbr noerr",
            "create partition primary size=2048",
            "format fs=fat32 quick label=\"WINPE\"",
            "active",
            "assign letter=W",
            "create partition primary",
            "format fs=ntfs quick label=\"WPDATA\"",
            "assign letter=V",
        ]) + "\r\n";
        Assert.Equal(expectedScript, capturedScript);

        // Divisão FAT32 (W:\): boot set do ADK + sources\boot.wim; NADA de WinProvision\ nem install.esd nem marcadores.
        Assert.True(fs.FileExists(@"W:\EFI\Boot\bootx64.efi"));
        Assert.True(fs.FileExists(@"W:\EFI\Microsoft\Boot\bcd"));
        Assert.True(fs.FileExists(@"W:\boot\bcd"));
        Assert.True(fs.FileExists(@"W:\boot\boot.sdi"));
        Assert.True(fs.FileExists(@"W:\bootmgr"));
        Assert.True(fs.FileExists(@"W:\bootmgr.efi"));
        Assert.True(fs.FileExists(@"W:\sources\boot.wim"));
        Assert.False(fs.FileExists(@"W:\WinProvision\WinPE\winpe-config.json"));
        Assert.False(fs.FileExists(@"W:\WinProvision\WinPE\winpe-manifest.json"));
        Assert.False(fs.FileExists(@"W:\sources\install.esd"));
        Assert.False(fs.FileExists($@"W:\{WinPeAutonomousMediaStager.MediaMarkerFileName}"));
        Assert.False(fs.FileExists($@"W:\{WinPeAutonomousMediaStager.BootFilesListFileName}"));

        // Divisão NTFS (V:\): WinProvision\{WinPE,Unattend,App}, $OEM$, $WinPEDriver$, $WinPEPackage$, sources\install.esd; NADA de boot.wim.
        Assert.True(fs.FileExists(@"V:\WinProvision\WinPE\winpe-config.json"));
        Assert.True(fs.FileExists(@"V:\WinProvision\WinPE\winpe-manifest.json"));
        Assert.True(fs.FileExists(@"V:\WinProvision\App\winprovision-profile.json"));
        Assert.True(fs.FileExists(@"V:\WinProvision\Unattend\autounattend.xml"));
        Assert.True(fs.FileExists(@"V:\$OEM$\$$\System32\custom.txt"));
        Assert.True(fs.FileExists(@"V:\$WinPEDriver$\nvme\nvme.inf"));
        Assert.True(fs.FileExists(@"V:\$WinPEPackage$\kb.msu"));
        Assert.True(fs.FileExists(@"V:\sources\install.esd"));
        Assert.False(fs.FileExists(@"V:\sources\boot.wim"));
        Assert.False(fs.FileExists(@"V:\EFI\Boot\bootx64.efi"));
        Assert.False(fs.FileExists($@"V:\{WinPeAutonomousMediaStager.MediaMarkerFileName}"));
        Assert.False(fs.FileExists($@"V:\{WinPeAutonomousMediaStager.BootFilesListFileName}"));

        // Integração: WinPeConfigLoader encontra a configuração em um único volume (V:\) quando ambos os volumes estão montados!
        var loaded = await new WinPeConfigLoader(fs).LoadAsync(["W:\\", "V:\\"]);
        Assert.True(loaded.IsSuccess, loaded.Message);
        Assert.Equal("V:\\", loaded.Value!.MediaRoot);
    }

    [Fact]
    public async Task CreateAsync_WhenVolumesMountLate_WaitsBeforeCopying()
    {
        var fs = await CreateStagedMediaAsync();
        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var formatted = false;
        var readsAfterFormat = 0;

        WinPeDiskProbeSnapshot Probe()
        {
            if (!formatted)
                return CreateBaseSnapshot(extraDisks: [usb]);

            string[] roots = ++readsAfterFormat < 4 ? ["Z:\\"] : ["Z:\\", "Y:\\"];
            return CreateBaseSnapshot(
                extraDisks: [usb with { PartitionCount = 2, VolumeRoots = roots }],
                extraVolumes: [.. roots.Select(r => new WinPeVolumeInfo(r, [1]))]);
        }

        var runner = new FakeProcessRunner((_, _) =>
        {
            formatted = true;
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var result = await CreateCreator(Probe, fs: fs, runner: runner).CreateAsync(MakeRequest(usb));

        Assert.True(result.IsSuccess, result.Message);
    }

    [Fact]
    public async Task CreateAsync_WhenPostDiskpartLettersDoNotBelongToTargetDisk_CopiesNothing()
    {
        var fs = await CreateStagedMediaAsync();
        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var otherDisk = MakeDisk(2, bus: WinPeStorageBusType.Sata, sizeBytes: 500 * GiB, volumeRoots: ["D:\\"]);

        var currentSnapshot = CreateBaseSnapshot(
            extraDisks: [usb, otherDisk],
            extraVolumes: [new WinPeVolumeInfo("D:\\", [2])]);

        var runner = new FakeProcessRunner((_, _) =>
        {
            // Simula cenário anômalo: uma das letras (Y:\) acabou pertencendo ao disco 2, não ao disco 1!
            currentSnapshot = CreateBaseSnapshot(
                extraDisks:
                [
                    usb with
                    {
                        PartitionStyle = WinPeDiskPartitionStyle.Mbr,
                        PartitionCount = 2,
                        VolumeRoots = ["Z:\\"],
                    },
                    otherDisk with
                    {
                        VolumeRoots = ["D:\\", "Y:\\"],
                    },
                ],
                extraVolumes:
                [
                    new WinPeVolumeInfo("D:\\", [2]),
                    new WinPeVolumeInfo("Z:\\", [1]),
                    new WinPeVolumeInfo("Y:\\", [2]),
                ]);

            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var creator = CreateCreator(() => currentSnapshot, fs: fs, runner: runner);
        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.DoesNotContain(fs.Files.Keys, p => p.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(fs.Files.Keys, p => p.StartsWith(@"Y:\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateAsync_WhenCopiedFileHashMismatches_FailsWithHashMismatch()
    {
        var fs = await CreateStagedMediaAsync();
        var usb = MakeUsbDisk(1, sizeBytes: 32 * GiB);
        var currentSnapshot = CreateBaseSnapshot(extraDisks: [usb]);

        fs.OnAfterCopy = (_, dst) =>
        {
            // Corrompe 1 byte (mantendo o mesmo tamanho!) em sources\boot.wim no destino FAT32.
            if (dst.EndsWith(@"sources\boot.wim", StringComparison.OrdinalIgnoreCase)
                && dst.StartsWith(@"Z:\", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = fs.Files[dst];
                bytes[0] ^= 0xFF;
            }
        };

        var runner = new FakeProcessRunner((_, _) =>
        {
            currentSnapshot = CreateBaseSnapshot(
                extraDisks:
                [
                    usb with
                    {
                        PartitionStyle = WinPeDiskPartitionStyle.Mbr,
                        PartitionCount = 2,
                        VolumeRoots = ["Z:\\", "Y:\\"],
                        Partitions =
                        [
                            new WinPeDiskPartitionEntry(1, Guid.Empty, Guid.Empty, 1 * MiB, 2048 * MiB, "Z:\\"),
                            new WinPeDiskPartitionEntry(2, Guid.Empty, Guid.Empty, 2049 * MiB, 29 * GiB, "Y:\\"),
                        ],
                    },
                ],
                extraVolumes:
                [
                    new WinPeVolumeInfo("Z:\\", [1]),
                    new WinPeVolumeInfo("Y:\\", [1]),
                ]);
            return new ProcessRunResult(0, string.Empty, string.Empty, false);
        });

        var creator = CreateCreator(() => currentSnapshot, fs: fs, runner: runner);
        var result = await creator.CreateAsync(MakeRequest(usb));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
    }

    private static async Task<FakeBuildFileSystem> CreateStagedMediaAsync(bool includeLocalInstallEsd = false)
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile($@"{AdkMediaDir}\EFI\Boot\bootx64.efi", "uefi-boot"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\EFI\Microsoft\Boot\bcd", "uefi-bcd"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\boot\bcd", "bios-bcd"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\boot\boot.sdi", "sdi"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\bootmgr", "bootmgr"u8.ToArray());
        fs.AddFile($@"{AdkMediaDir}\bootmgr.efi", "bootmgr-efi"u8.ToArray());
        fs.AddFile(BuiltBootWim, "custom-boot-wim"u8.ToArray());

        fs.AddTextFile(@"C:\SrcOem\$$\System32\custom.txt", "oem-win");
        fs.AddTextFile(@"C:\SrcDrivers\nvme\nvme.inf", "driver");
        fs.AddTextFile(@"C:\SrcPackages\kb.msu", "msu");
        fs.AddTextFile(@"C:\SrcBootstrap\WinProvision.Store-2.0.0-x64.msi", "msi");
        fs.AddTextFile(@"C:\SrcBootstrap\winprovision-profile.json", "{\"name\":\"padrao\"}");

        string? localImagePath = null;
        if (includeLocalInstallEsd)
        {
            localImagePath = @"C:\Images\install.esd";
            fs.AddFile(localImagePath, "fake-install-esd"u8.ToArray());
        }

        var config = new WinPeAutonomousConfig
        {
            MediaId = Guid.Parse("22222222-3333-4444-5555-666666666666"),
            Image = new WinPeImageConfig
            {
                Source = includeLocalInstallEsd ? WinPeImageSource.LocalMedia : WinPeImageSource.DownloadEsd,
            },
        };

        var env = new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, @"C:\ADK\dism.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, @"C:\ADK\winpe.wim", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, @"C:\ADK\oscdimg.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

        var stage = await new WinPeAutonomousMediaStager(fs).StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: env,
            Config: config,
            BootWimPath: BuiltBootWim,
            OutputDirectory: MediaDir,
            AnswerFileContent: Encoding.UTF8.GetBytes(ValidAnswerXml),
            OemSourceDirectory: @"C:\SrcOem",
            DriversSourceDirectory: @"C:\SrcDrivers",
            PackagesSourceDirectory: @"C:\SrcPackages",
            BootstrapSourceDirectory: @"C:\SrcBootstrap",
            LocalImageSourcePath: localImagePath));

        Assert.True(stage.IsSuccess, stage.Message);
        return fs;
    }

    private static WinPeUsbMediaCreator CreateCreator(
        WinPeDiskProbeSnapshot snapshot,
        FakeBuildFileSystem? fs = null,
        FakeHostContext? host = null,
        FakeProcessRunner? runner = null,
        PrivilegeLevel privilege = PrivilegeLevel.Administrator) =>
        CreateCreator(() => snapshot, fs, host, runner, privilege);

    private static WinPeUsbMediaCreator CreateCreator(
        Func<WinPeDiskProbeSnapshot> snapshotFactory,
        FakeBuildFileSystem? fs = null,
        FakeHostContext? host = null,
        FakeProcessRunner? runner = null,
        PrivilegeLevel privilege = PrivilegeLevel.Administrator) =>
        new(
            runner ?? new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false)),
            new FakeExecutionEnvironment(privilege),
            new FakeDiskProbe(snapshotFactory),
            fs ?? new FakeBuildFileSystem(),
            host ?? new FakeHostContext(),
            diskpartPath: @"C:\Windows\System32\diskpart.exe",
            settleDelay: TimeSpan.Zero);

    private static WinPeUsbMediaCreationRequest MakeRequest(
        WinPeDiskInfo usb,
        bool confirmErase = true,
        bool allowLargeDisk = false) =>
        new(
            MediaDirectory: MediaDir,
            DiskNumber: usb.DiskNumber,
            ExpectedModel: usb.Model,
            ExpectedSerial: usb.SerialNumber,
            ExpectedSizeBytes: usb.SizeBytes,
            ConfirmErase: confirmErase,
            AllowLargeDisk: allowLargeDisk);

    private static WinPeDiskProbeSnapshot CreateBaseSnapshot(
        IReadOnlyList<WinPeDiskInfo>? extraDisks = null,
        IReadOnlyList<WinPeVolumeInfo>? extraVolumes = null)
    {
        var disks = new List<WinPeDiskInfo>
        {
            MakeDisk(0, bus: WinPeStorageBusType.Nvme, sizeBytes: 512 * GiB, volumeRoots: ["C:\\"]),
        };
        if (extraDisks is not null)
            disks.AddRange(extraDisks);

        var volumes = new List<WinPeVolumeInfo>
        {
            new("C:\\", [0]),
        };
        if (extraVolumes is not null)
            volumes.AddRange(extraVolumes);

        return new WinPeDiskProbeSnapshot(WinPeFirmwareType.Uefi, null, disks, volumes);
    }

    private static WinPeDiskInfo MakeUsbDisk(
        int number,
        string? model = "SanDisk Ultra",
        string? serial = "SER-USB-1",
        long sizeBytes = 32 * GiB,
        bool isOffline = false,
        bool isReadOnly = false,
        string? probeError = null,
        IReadOnlyList<string>? volumeRoots = null) =>
        MakeDisk(
            number,
            bus: WinPeStorageBusType.Usb,
            isRemovable: true,
            model: model,
            serial: serial,
            sizeBytes: sizeBytes,
            isOffline: isOffline,
            isReadOnly: isReadOnly,
            probeError: probeError,
            volumeRoots: volumeRoots);

    private static WinPeDiskInfo MakeDisk(
        int number,
        WinPeStorageBusType bus,
        bool isRemovable = false,
        string? model = null,
        string? serial = null,
        long sizeBytes = 256 * GiB,
        bool isOffline = false,
        bool isReadOnly = false,
        string? probeError = null,
        IReadOnlyList<string>? volumeRoots = null) =>
        new(
            DiskNumber: number,
            Model: model ?? $"Disk-{number}",
            SerialNumber: serial ?? $"SER-{number}",
            SizeBytes: sizeBytes,
            BusType: bus,
            IsRemovableMedia: isRemovable,
            IncursSeekPenalty: false,
            TrimEnabled: true,
            IsReadOnly: isReadOnly,
            IsOffline: isOffline,
            PartitionStyle: WinPeDiskPartitionStyle.Mbr,
            PartitionCount: 1,
            VolumeRoots: volumeRoots ?? [],
            ProbeError: probeError);

    private sealed class FakeExecutionEnvironment(PrivilegeLevel privilege) : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? explicitPhase = null) =>
            new(ExecutionPhase.Interactive, privilege, true, "x64");
    }

    private sealed class FakeDiskProbe(Func<WinPeDiskProbeSnapshot> factory) : IWinPeDiskProbe
    {
        public Task<OperationResult<WinPeDiskProbeSnapshot>> ProbeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(factory()));
    }

    private sealed class FakeHostContext : IWinPeUsbHostContext
    {
        public string SystemDirectory { get; init; } = @"C:\Windows\System32";
        public string ExecutableDirectory { get; init; } = @"C:\Program Files\WinProvision";
        public string TempDirectory { get; init; } = @"C:\Temp";
        public WinPeSystemBootProbeResult BootProbeResult { get; init; } =
            new(true, new HashSet<int> { 0 });
        public IReadOnlySet<char> OccupiedDriveLetters { get; init; } = new HashSet<char> { 'C' };

        public WinPeSystemBootProbeResult ProbeSystemBootDisks() => BootProbeResult;

        public IReadOnlySet<char> GetOccupiedDriveLetters() => OccupiedDriveLetters;
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, CancellationToken, ProcessRunResult> handler) : IProcessRunner
    {
        public List<ProcessRunOptions> Invocations { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Invocations.Add(options);
            return Task.FromResult(handler(options, cancellationToken));
        }
    }

    private sealed class RecordingProgress : IProgress<OperationProgress>
    {
        public List<OperationProgress> Reported { get; } = [];

        public void Report(OperationProgress value) => Reported.Add(value);
    }
}
