using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Disk;
using WinProvision.Extensions.WinPe.Ffu;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeFfuBackupTests
{
    private const long GiB = WinPeDiskSelector.BytesPerGiB;
    private static readonly Guid TestMediaId = Guid.Parse("22222222-3333-4444-5555-666666666666");
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 26, 14, 30, 0, TimeSpan.Zero);

    private static WinPeDiskInfo MakeDisk(
        int number,
        long sizeGb = 100,
        WinPeStorageBusType bus = WinPeStorageBusType.Nvme,
        bool removable = false,
        bool? seekPenalty = false,
        WinPeDiskPartitionStyle style = WinPeDiskPartitionStyle.Gpt,
        int partitions = 3,
        IReadOnlyList<string>? volumeRoots = null) =>
        new(
            DiskNumber: number,
            Model: $"FakeDisk-{number}",
            SerialNumber: $"SER-{number}",
            SizeBytes: sizeGb * GiB,
            BusType: bus,
            IsRemovableMedia: removable,
            IncursSeekPenalty: seekPenalty,
            TrimEnabled: seekPenalty == false,
            IsReadOnly: false,
            IsOffline: false,
            PartitionStyle: style,
            PartitionCount: partitions,
            VolumeRoots: volumeRoots ?? []);

    private static WinPeAutonomousConfig MakeConfig(
        bool enabled = true,
        bool abortOnFailure = true,
        WinPeFfuCompression compress = WinPeFfuCompression.Default,
        int? splitSizeMb = null,
        bool verifySha256 = true,
        WinPeWipeScope wipeScope = WinPeWipeScope.OsDiskOnly,
        WinPeFfuDestinationConfig? destination = null) =>
        new()
        {
            MediaId = TestMediaId,
            Disk = new WinPeDiskConfig
            {
                WipeScope = wipeScope,
            },
            Ffu = new WinPeFfuConfig
            {
                Enabled = enabled,
                AbortOnFailure = abortOnFailure,
                Compress = compress,
                SplitSizeMb = splitSizeMb,
                VerifySha256 = verifySha256,
                Destination = destination ?? new WinPeFfuDestinationConfig
                {
                    Mode = WinPeFfuDestinationMode.ExternalDrive,
                    RelativePath = "Backups",
                },
            },
        };

    private static WinPeFfuBackupRequest MakeRequest(
        WinPeAutonomousConfig config,
        WinPeDiskInfo? osDisk = null,
        IReadOnlyList<WinPeDiskInfo>? secondaryToWipe = null,
        IReadOnlyList<WinPeDiskInfo>? extraDisks = null,
        IReadOnlyList<WinPeVolumeInfo>? extraVolumes = null,
        string? externalDestRoot = "E:\\")
    {
        osDisk ??= MakeDisk(0, sizeGb: 100, volumeRoots: ["C:\\"]);
        var usbBackupDisk = MakeDisk(2, sizeGb: 500, bus: WinPeStorageBusType.Usb, removable: true, seekPenalty: null, volumeRoots: ["E:\\"]);

        var disks = new List<WinPeDiskInfo> { osDisk };
        if (secondaryToWipe is not null)
            disks.AddRange(secondaryToWipe);
        if (extraDisks is not null)
            disks.AddRange(extraDisks);
        disks.Add(usbBackupDisk);

        var volumes = new List<WinPeVolumeInfo>
        {
            new("C:\\", [osDisk.DiskNumber]),
            new("E:\\", [usbBackupDisk.DiskNumber]),
        };
        if (extraVolumes is not null)
            volumes.AddRange(extraVolumes);

        var snapshot = new WinPeDiskProbeSnapshot(WinPeFirmwareType.Uefi, null, disks, volumes);
        var disksToWipe = new List<WinPeDiskInfo> { osDisk };
        if (secondaryToWipe is not null)
            disksToWipe.AddRange(secondaryToWipe);

        var plan = new WinPeDiskSelectionPlan(
            OsDisk: osDisk,
            DisksToWipe: disksToWipe,
            SecondaryDisksToWipe: secondaryToWipe ?? [],
            ProtectedDisks: [],
            UntouchedDisks: [],
            ResolvedLayout: WinPePartitionLayout.Gpt,
            ExpectedTargets: disksToWipe.Select(WinPeDiskIdentity.FromDisk).ToList());

        return new WinPeFfuBackupRequest(config, snapshot, plan, ExternalDestinationRoot: externalDestRoot);
    }

    [Fact]
    public async Task DisabledInConfigSkipsWithoutRunningAnyProcess()
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe();
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var request = MakeRequest(MakeConfig(enabled: false));
        var result = await service.CaptureAsync(request);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(WinPeFfuBackupOutcome.SkippedDisabled, result.Value!.Outcome);
        Assert.False(result.Value.BackupCreated);
        Assert.True(result.Value.ShouldProceedWithoutBackup);
        Assert.Empty(runner.Invocations);
        Assert.Equal(0, probe.SourceInspections);
        Assert.Equal(0, probe.DestinationInspections);
    }

    [Fact]
    public async Task EmptyOsDiskSkipsWithWarningWithoutRunningDism()
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe();
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var emptyDisk = MakeDisk(0, style: WinPeDiskPartitionStyle.Raw, partitions: 0, volumeRoots: []);
        var request = MakeRequest(MakeConfig(enabled: true), osDisk: emptyDisk);
        var result = await service.CaptureAsync(request);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(WinPeFfuBackupOutcome.SkippedEmptyDisk, result.Value!.Outcome);
        Assert.True(result.Value.ShouldProceedWithoutBackup);
        Assert.Single(result.Value.Warnings);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task CapturesOsDiskOnlyViaDismToPartialRenamesWritesSha256ManifestAndReportsProgress()
    {
        var fs = new FakeFfuFileSystem();
        var runner = new FakeProcessRunner(options =>
        {
            var imageArg = options.Arguments.Single(a => a.StartsWith("/ImageFile:", StringComparison.Ordinal));
            var partialPath = imageArg["/ImageFile:".Length..];
            Assert.EndsWith(".ffu.partial", partialPath, StringComparison.Ordinal);

            options.OnStandardOutput?.Invoke("[======                     25.0%                          ]");
            options.OnStandardOutput?.Invoke("[================           62.5%                          ]");
            options.OnStandardOutput?.Invoke("[==========================100.0%==========================]");

            fs.AddBinaryFile(partialPath, 12L * GiB, new string('b', 64));
            return new ProcessRunResult(0, "The operation completed successfully.", string.Empty, false);
        });

        var probe = new FakeFfuProbe(
            sourceStatus: new WinPeFfuDiskGuardStatus(HasBitLocker: false, HasActiveVss: false, EstimatedUsedBytes: 40L * GiB),
            destinationInfo: new WinPeFfuDestinationVolumeInfo("E:\\", "NTFS", 250L * GiB, IsNetworkShare: false));

        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var secondaryDisk = MakeDisk(1, sizeGb: 500, bus: WinPeStorageBusType.Sata, seekPenalty: true, volumeRoots: ["D:\\"]);
        var request = MakeRequest(
            MakeConfig(enabled: true, wipeScope: WinPeWipeScope.AllInternal, verifySha256: true),
            secondaryToWipe: [secondaryDisk],
            extraVolumes: [new WinPeVolumeInfo("D:\\", [1])]);

        var progressEvents = new List<OperationProgress>();
        var result = await service.CaptureAsync(request, new SynchronousProgress<OperationProgress>(progressEvents.Add));

        Assert.True(result.IsSuccess, result.Message);
        var value = result.Value!;
        Assert.Equal(WinPeFfuBackupOutcome.Captured, value.Outcome);
        Assert.True(value.BackupCreated);
        Assert.False(value.ShouldProceedWithoutBackup);
        Assert.Equal(12L * GiB, value.CapturedBytes);

        // Apenas uma invocação do DISM e exclusivamente para o Disco 0 (disco do Windows).
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal(@"X:\dism.exe", invocation.FileName);
        Assert.Contains("/Capture-Ffu", invocation.Arguments);
        Assert.Contains(@"/CaptureDrive:\\.\PhysicalDrive0", invocation.Arguments);
        Assert.Contains("/Compress:default", invocation.Arguments);

        var expectedFfu = @"E:\Backups\backup-disk0-20261226-143000.ffu";
        Assert.Equal(expectedFfu, value.PrimaryImagePath);
        Assert.True(fs.FileExists(expectedFfu));
        Assert.False(fs.FileExists(expectedFfu + ".partial"));

        // Progresso lido da saída do DISM.
        var capturePercents = progressEvents
            .Where(p => p.Stage == "ffu.capture" && p.Percentage.HasValue)
            .Select(p => p.Percentage!.Value)
            .ToList();
        Assert.Contains(25.0, capturePercents);
        Assert.Contains(62.5, capturePercents);
        Assert.Contains(100.0, capturePercents);

        // Arquivo .sha256 e backup-manifest.json válidos (NativeAOT round-trip).
        Assert.NotNull(value.Sha256FilePath);
        Assert.True(fs.FileExists(value.Sha256FilePath!));
        Assert.Contains(new string('b', 64), fs.ReadAllText(value.Sha256FilePath!));

        Assert.NotNull(value.ManifestPath);
        var manifestJson = fs.ReadAllText(value.ManifestPath!);
        var roundTrip = WinPeConfigSerializer.DeserializeFfuBackupManifest(manifestJson!);
        Assert.True(roundTrip.IsSuccess, roundTrip.Message);
        Assert.Equal(0, roundTrip.Value!.SourceDiskNumber);
        Assert.Equal(TestMediaId, roundTrip.Value.MediaId);
        var entry = Assert.Single(roundTrip.Value.Files);
        Assert.Equal("backup-disk0-20261226-143000.ffu", entry.FileName);
        Assert.Equal(12L * GiB, entry.SizeBytes);
        Assert.Equal(new string('b', 64), entry.Sha256);
    }

    [Fact]
    public async Task RejectsMbrDiskAccordingToAbortPolicyWithDefaultAbort()
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe();
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var mbrDisk = MakeDisk(0, style: WinPeDiskPartitionStyle.Mbr, partitions: 2, volumeRoots: ["C:\\"]);

        // Padrão (AbortOnFailure = true) -> aborta.
        var abortConfig = MakeConfig(enabled: true);
        Assert.True(abortConfig.Ffu.AbortOnFailure);
        var aborted = await service.CaptureAsync(MakeRequest(abortConfig, osDisk: mbrDisk));
        Assert.False(aborted.IsSuccess);
        Assert.Equal(OperationErrorCode.NotSupported, aborted.ErrorCode);
        Assert.Equal(WinPeFfuBackupOutcome.Aborted, aborted.Value!.Outcome);
        Assert.False(aborted.Value.ShouldProceedWithoutBackup);
        Assert.Contains("MBR", aborted.Message, StringComparison.OrdinalIgnoreCase);

        // AbortOnFailure = false -> prossegue sem backup com aviso.
        var proceedConfig = MakeConfig(enabled: true, abortOnFailure: false);
        var skipped = await service.CaptureAsync(MakeRequest(proceedConfig, osDisk: mbrDisk));
        Assert.True(skipped.IsSuccess, skipped.Message);
        Assert.Equal(WinPeFfuBackupOutcome.SkippedAfterFailure, skipped.Value!.Outcome);
        Assert.False(skipped.Value.BackupCreated);
        Assert.True(skipped.Value.ShouldProceedWithoutBackup);
        Assert.Single(skipped.Value.Warnings);
        Assert.Empty(runner.Invocations);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    public async Task RejectsBitLockerAndVssAccordingToAbortPolicy(
        bool hasBitLocker,
        bool hasVss,
        bool abortOnFailure)
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe(
            sourceStatus: new WinPeFfuDiskGuardStatus(
                HasBitLocker: hasBitLocker,
                HasActiveVss: hasVss,
                BitLockerDetail: hasBitLocker ? "C: criptografado" : null,
                VssDetail: hasVss ? "shadow copy ativa" : null));
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var result = await service.CaptureAsync(MakeRequest(MakeConfig(enabled: true, abortOnFailure: abortOnFailure)));

        Assert.Empty(runner.Invocations);
        if (abortOnFailure)
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(WinPeFfuBackupOutcome.Aborted, result.Value!.Outcome);
            Assert.False(result.Value.ShouldProceedWithoutBackup);
        }
        else
        {
            Assert.True(result.IsSuccess, result.Message);
            Assert.Equal(WinPeFfuBackupOutcome.SkippedAfterFailure, result.Value!.Outcome);
            Assert.True(result.Value.ShouldProceedWithoutBackup);
            Assert.NotEmpty(result.Value.Warnings);
        }

        var expectedTerm = hasBitLocker ? "BitLocker" : "VSS";
        Assert.Contains(expectedTerm, result.Value!.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectsDestinationOnCapturedDiskOrWipedDiskOrRamdiskX()
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe();
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var secondaryDisk = MakeDisk(1, sizeGb: 500, bus: WinPeStorageBusType.Sata, seekPenalty: true, volumeRoots: ["D:\\"]);
        var config = MakeConfig(enabled: true, wipeScope: WinPeWipeScope.AllInternal);

        // 1. Mesmo disco capturado (C:\ no Disco 0).
        var onCaptured = await service.CaptureAsync(MakeRequest(
            config,
            secondaryToWipe: [secondaryDisk],
            extraVolumes: [new WinPeVolumeInfo("D:\\", [1])],
            externalDestRoot: "C:\\"));
        Assert.False(onCaptured.IsSuccess);
        Assert.Contains("próprio disco capturado", onCaptured.Message, StringComparison.OrdinalIgnoreCase);

        // 2. Disco secundário que será formatado (D:\ no Disco 1).
        var onWiped = await service.CaptureAsync(MakeRequest(
            config,
            secondaryToWipe: [secondaryDisk],
            extraVolumes: [new WinPeVolumeInfo("D:\\", [1])],
            externalDestRoot: "D:\\"));
        Assert.False(onWiped.IsSuccess);
        Assert.Contains("será formatado", onWiped.Message, StringComparison.OrdinalIgnoreCase);

        // 3. RAMDisk X:\.
        var onRamdisk = await service.CaptureAsync(MakeRequest(config, externalDestRoot: "X:\\"));
        Assert.False(onRamdisk.IsSuccess);
        Assert.Contains("X:\\", onRamdisk.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(runner.Invocations);
    }

    [Theory]
    [InlineData("FAT32")]
    [InlineData("FAT")]
    [InlineData("FAT16")]
    [InlineData("CDFS")]
    public async Task RejectsFat32AndUnsupportedDestinationFileSystemsEvenWithSplit(string fileSystem)
    {
        var runner = new FakeProcessRunner();
        var probe = new FakeFfuProbe(
            destinationInfo: new WinPeFfuDestinationVolumeInfo("E:\\", fileSystem, 500L * GiB, IsNetworkShare: false));
        var fs = new FakeFfuFileSystem();
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        // Mesmo com Compress=None + SplitSizeMb, FAT32 é sempre recusado.
        var config = MakeConfig(enabled: true, compress: WinPeFfuCompression.None, splitSizeMb: 3500);
        var result = await service.CaptureAsync(MakeRequest(config));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.NotSupported, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task EnforcesFreeSpaceWithSafetyMarginAndWarnsWhenCompressedFitsUsedOnly()
    {
        var fs = new FakeFfuFileSystem();
        var runner = new FakeProcessRunner(options =>
        {
            var partialPath = options.Arguments.Single(a => a.StartsWith("/ImageFile:", StringComparison.Ordinal))["/ImageFile:".Length..];
            fs.AddBinaryFile(partialPath, 20L * GiB, new string('c', 64));
            return new ProcessRunResult(0, "100.0%", string.Empty, false);
        });

        // Uncompressed em disco de 100 GiB exige 105 GiB + 512 MiB -> 102 GiB deve falhar.
        var tightProbe = new FakeFfuProbe(
            destinationInfo: new WinPeFfuDestinationVolumeInfo("E:\\", "exFAT", 102L * GiB, IsNetworkShare: false));
        var serviceTight = new WinPeFfuBackupService(runner, tightProbe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");
        var tightResult = await serviceTight.CaptureAsync(MakeRequest(MakeConfig(enabled: true, compress: WinPeFfuCompression.None)));
        Assert.False(tightResult.IsSuccess);
        Assert.Contains("espaço livre insuficiente", tightResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(runner.Invocations);

        // Compressed com 30 GiB usados exige 33 GiB + 512 MiB -> 50 GiB (< 100 GiB bruto) deve passar com aviso.
        var usedProbe = new FakeFfuProbe(
            sourceStatus: new WinPeFfuDiskGuardStatus(false, false, EstimatedUsedBytes: 30L * GiB),
            destinationInfo: new WinPeFfuDestinationVolumeInfo("E:\\", "exFAT", 50L * GiB, IsNetworkShare: false));
        var serviceCompressed = new WinPeFfuBackupService(runner, usedProbe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");
        var okResult = await serviceCompressed.CaptureAsync(MakeRequest(MakeConfig(enabled: true, compress: WinPeFfuCompression.Default)));
        Assert.True(okResult.IsSuccess, okResult.Message);
        Assert.Single(okResult.Value!.Warnings);
    }

    [Fact]
    public async Task RemovesPartialAndFailsWhenDismExitsNonZeroOrCreatesEmptyFile()
    {
        // Caso 1: ExitCode != 0 com .partial deixado no disco -> remove .partial e não renomeia.
        var fs1 = new FakeFfuFileSystem();
        var runner1 = new FakeProcessRunner(options =>
        {
            var partialPath = options.Arguments.Single(a => a.StartsWith("/ImageFile:", StringComparison.Ordinal))["/ImageFile:".Length..];
            fs1.AddBinaryFile(partialPath, 1024, new string('d', 64));
            return new ProcessRunResult(87, string.Empty, "Error: 87", false);
        });

        var svc1 = new WinPeFfuBackupService(runner1, new FakeFfuProbe(), fs1, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");
        var fail1 = await svc1.CaptureAsync(MakeRequest(MakeConfig(enabled: true)));
        Assert.False(fail1.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, fail1.ErrorCode);
        Assert.Equal(87, fail1.NativeExitCode);
        Assert.False(fs1.FileExists(@"E:\Backups\backup-disk0-20261226-143000.ffu"));
        Assert.False(fs1.FileExists(@"E:\Backups\backup-disk0-20261226-143000.ffu.partial"));

        // Caso 2: ExitCode == 0 mas .partial com 0 bytes -> remove .partial e não renomeia.
        var fs2 = new FakeFfuFileSystem();
        var runner2 = new FakeProcessRunner(options =>
        {
            var partialPath = options.Arguments.Single(a => a.StartsWith("/ImageFile:", StringComparison.Ordinal))["/ImageFile:".Length..];
            fs2.AddBinaryFile(partialPath, 0, new string('0', 64));
            return new ProcessRunResult(0, "100.0%", string.Empty, false);
        });

        var svc2 = new WinPeFfuBackupService(runner2, new FakeFfuProbe(), fs2, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");
        var fail2 = await svc2.CaptureAsync(MakeRequest(MakeConfig(enabled: true)));
        Assert.False(fail2.IsSuccess);
        Assert.Contains("vazio", fail2.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(fs2.FileExists(@"E:\Backups\backup-disk0-20261226-143000.ffu"));
        Assert.False(fs2.FileExists(@"E:\Backups\backup-disk0-20261226-143000.ffu.partial"));
    }

    [Fact]
    public async Task SplitFfuRequiresUncompressedAndProducesManifestWithAllSfuParts()
    {
        var fs = new FakeFfuFileSystem();
        var runner = new FakeProcessRunner(options =>
        {
            if (options.Arguments.Contains("/Capture-Ffu"))
            {
                var partialPath = options.Arguments.Single(a => a.StartsWith("/ImageFile:", StringComparison.Ordinal))["/ImageFile:".Length..];
                fs.AddBinaryFile(partialPath, 8L * GiB, new string('e', 64));
                return new ProcessRunResult(0, "100.0%", string.Empty, false);
            }

            if (options.Arguments.Contains("/Split-Ffu"))
            {
                var sfuArg = options.Arguments.Single(a => a.StartsWith("/SFUFile:", StringComparison.Ordinal))["/SFUFile:".Length..];
                var sfu2 = Path.ChangeExtension(sfuArg, null) + "2.sfu";
                fs.AddBinaryFile(sfuArg, 4L * GiB, new string('1', 64));
                fs.AddBinaryFile(sfu2, 4L * GiB, new string('2', 64));
                return new ProcessRunResult(0, "100.0%", string.Empty, false);
            }

            return new ProcessRunResult(1, string.Empty, "unexpected", false);
        });

        var probe = new FakeFfuProbe(
            destinationInfo: new WinPeFfuDestinationVolumeInfo("E:\\", "NTFS", 400L * GiB, IsNetworkShare: false));
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        // Split com Compress=Default deve ser recusado.
        var bad = await service.CaptureAsync(MakeRequest(MakeConfig(enabled: true, compress: WinPeFfuCompression.Default, splitSizeMb: 4000)));
        Assert.False(bad.IsSuccess);
        Assert.Empty(runner.Invocations);

        // Split com Compress=None executa Capture-Ffu + Split-Ffu e remove o .ffu monolítico.
        var ok = await service.CaptureAsync(MakeRequest(MakeConfig(enabled: true, compress: WinPeFfuCompression.None, splitSizeMb: 4000)));
        Assert.True(ok.IsSuccess, ok.Message);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.Equal(2, ok.Value!.OutputFilePaths.Count);
        Assert.False(fs.FileExists(@"E:\Backups\backup-disk0-20261226-143000.ffu"));
        Assert.Equal(2, ok.Value.Manifest!.Files.Count);
    }

    [Fact]
    public async Task NetworkShareConnectsDisconnectsAndRedactsPasswordOnFailure()
    {
        const string secretPassword = "SuperSecretFfuPassword99!";
        var fs = new FakeFfuFileSystem();
        var runner = new FakeProcessRunner(options =>
        {
            if (options.FileName.EndsWith("net.exe", StringComparison.OrdinalIgnoreCase))
            {
                if (options.Arguments.Contains("/delete"))
                    return new ProcessRunResult(0, "deleted", string.Empty, false);
                return new ProcessRunResult(0, "connected", string.Empty, false);
            }

            // Simula erro do DISM contendo a senha na mensagem para garantir redação.
            return new ProcessRunResult(5, string.Empty, $"Access denied using {secretPassword}", false);
        });

        var probe = new FakeFfuProbe(
            destinationInfo: new WinPeFfuDestinationVolumeInfo(@"\\srv\backups\winpe", "SMB", 300L * GiB, IsNetworkShare: true));
        var service = new WinPeFfuBackupService(runner, probe, fs, new FixedTimeProvider(FixedUtcNow), @"X:\dism.exe", @"X:\net.exe");

        var config = MakeConfig(
            enabled: true,
            destination: new WinPeFfuDestinationConfig
            {
                Mode = WinPeFfuDestinationMode.NetworkShare,
                UncPath = @"\\srv\backups",
                RelativePath = "winpe",
                Username = "backupuser",
                Password = secretPassword,
            });

        var result = await service.CaptureAsync(MakeRequest(config, externalDestRoot: null));

        Assert.False(result.IsSuccess);
        Assert.DoesNotContain(secretPassword, result.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(secretPassword, result.Value?.FailureReason ?? string.Empty, StringComparison.Ordinal);

        // Deve ter conectado, tentado DISM e desconectado no finally.
        Assert.Equal(3, runner.Invocations.Count);
        Assert.Contains("/delete", runner.Invocations[2].Arguments);
    }

    [Fact]
    public void ParsersDetectDismProgressManageBdeBitLockerAndVssAdminShadows()
    {
        Assert.True(WinPeFfuBackupService.TryParseDismProgress("[======= 37.5%       ]", out var pct));
        Assert.Equal(37.5, pct, 2);
        Assert.False(WinPeFfuBackupService.TryParseDismProgress("Deployment Image Servicing and Management tool", out _));

        Assert.True(WinPeFfuEnvironmentProbe.IsBitLockerActiveFromManageBdeOutput("Conversion Status:    Fully Encrypted\nPercentage Encrypted: 100.0%\nProtection Status:    Protection On"));
        Assert.True(WinPeFfuEnvironmentProbe.IsBitLockerActiveFromManageBdeOutput("Porcentagem Criptografada: 42,5%"));
        Assert.False(WinPeFfuEnvironmentProbe.IsBitLockerActiveFromManageBdeOutput("Conversion Status:    Fully Decrypted\nPercentage Encrypted: 0.0%\nProtection Status:    Protection Off"));

        Assert.True(WinPeFfuEnvironmentProbe.HasActiveVssFromVssAdminOutput("Contents of shadow copy set ID: {1}\n   Shadow Copy ID: {2}", 0));
        Assert.False(WinPeFfuEnvironmentProbe.HasActiveVssFromVssAdminOutput("No items found that satisfy the query.", 0));
        Assert.False(WinPeFfuEnvironmentProbe.HasActiveVssFromVssAdminOutput("Shadow Copy ID: {2}", 1));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class SynchronousProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, ProcessRunResult>? handler = null) : IProcessRunner
    {
        public List<ProcessRunOptions> Invocations { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Invocations.Add(options);
            var result = handler is not null
                ? handler(options)
                : new ProcessRunResult(0, string.Empty, string.Empty, false);
            return Task.FromResult(result);
        }
    }

    private sealed class FakeFfuProbe(
        WinPeFfuDiskGuardStatus? sourceStatus = null,
        WinPeFfuDestinationVolumeInfo? destinationInfo = null) : IWinPeFfuEnvironmentProbe
    {
        public int SourceInspections { get; private set; }
        public int DestinationInspections { get; private set; }

        public Task<OperationResult<WinPeFfuDiskGuardStatus>> InspectSourceDiskAsync(
            WinPeDiskInfo osDisk,
            CancellationToken cancellationToken = default)
        {
            SourceInspections++;
            return Task.FromResult(OperationResults.Ok(
                sourceStatus ?? new WinPeFfuDiskGuardStatus(HasBitLocker: false, HasActiveVss: false, EstimatedUsedBytes: 40L * GiB)));
        }

        public Task<OperationResult<WinPeFfuDestinationVolumeInfo>> InspectDestinationAsync(
            string destinationPath,
            bool isNetworkShare,
            CancellationToken cancellationToken = default)
        {
            DestinationInspections++;
            return Task.FromResult(OperationResults.Ok(
                destinationInfo ?? new WinPeFfuDestinationVolumeInfo("E:\\", "NTFS", 300L * GiB, isNetworkShare)));
        }
    }

    private sealed class FakeFfuFileSystem : IWinPeFfuFileSystem
    {
        private readonly Dictionary<string, string> _textFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (long Length, string Sha256)> _binaryFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddBinaryFile(string path, long length, string sha256)
        {
            _binaryFiles[path] = (length, sha256);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public string? ReadAllText(string path) => _textFiles.TryGetValue(path, out var text) ? text : null;

        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public bool FileExists(string path) => _textFiles.ContainsKey(path) || _binaryFiles.ContainsKey(path);
        public void CreateDirectory(string path) => _dirs.Add(path);

        public long GetFileLength(string path) =>
            _binaryFiles.TryGetValue(path, out var bin)
                ? bin.Length
                : _textFiles.TryGetValue(path, out var text)
                    ? text.Length
                    : throw new FileNotFoundException("Arquivo fake não encontrado.", path);

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false)
        {
            if (!overwrite && FileExists(destinationPath))
                throw new IOException($"Destino já existe: '{destinationPath}'.");

            if (_binaryFiles.Remove(sourcePath, out var bin))
            {
                AddBinaryFile(destinationPath, bin.Length, bin.Sha256);
                return;
            }

            if (_textFiles.Remove(sourcePath, out var text))
            {
                WriteAllText(destinationPath, text);
                return;
            }

            throw new FileNotFoundException("Origem fake não encontrada.", sourcePath);
        }

        public void DeleteFile(string path)
        {
            _binaryFiles.Remove(path);
            _textFiles.Remove(path);
        }

        public IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern)
        {
            var prefix = directoryPath.EndsWith('\\') ? directoryPath : directoryPath + "\\";
            var starIndex = searchPattern.IndexOf('*');
            var namePrefix = starIndex > 0 ? searchPattern[..starIndex] : string.Empty;
            var nameSuffix = starIndex >= 0 ? searchPattern[(starIndex + 1)..] : searchPattern;

            return _binaryFiles.Keys
                .Concat(_textFiles.Keys)
                .Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Where(p =>
                {
                    var name = Path.GetFileName(p);
                    return name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)
                        && name.EndsWith(nameSuffix, StringComparison.OrdinalIgnoreCase);
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public void WriteAllText(string path, string content)
        {
            _textFiles[path] = content;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                _dirs.Add(dir);
        }

        public Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_binaryFiles.TryGetValue(path, out var bin))
                return Task.FromResult(bin.Sha256);
            throw new FileNotFoundException("Arquivo binário fake não encontrado.", path);
        }
    }
}
