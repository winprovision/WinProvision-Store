using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.Provisioning;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using WinProvision.Extensions.WinPe.Agent;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class IncludeOfficialEsdTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("wp-include-esd-").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task DismApplierOmitsSetupAndWinPeIndexesReadsLanguageAndResolvesByEditionId()
    {
        var runner = new FakeEsdDismRunner();
        var applier = new DismWinPeImageApplier(runner, @"C:\Windows\System32\dism.exe");

        var editions = await applier.ListEditionsAsync(@"D:\sources\install.esd");
        Assert.True(editions.IsSuccess, editions.Message);
        Assert.Equal(2, editions.Value!.Count);
        Assert.Equal(4, editions.Value[0].Index);
        Assert.Equal("Core", editions.Value[0].EditionId);
        Assert.Equal(["pt-BR"], editions.Value[0].Languages);
        Assert.Equal(5, editions.Value[1].Index);
        Assert.Equal("Professional", editions.Value[1].EditionId);
        Assert.Equal(["pt-BR"], editions.Value[1].Languages);

        var resolved = await applier.ResolveIndexAsync(new WinPeImageApplyRequest(
            ImagePath: @"D:\sources\install.esd",
            SplitPartPaths: [],
            EditionId: "Professional",
            EditionIndex: null,
            ApplyDirectory: @"W:\",
            CompactOs: false,
            ScratchDirectory: @"W:\_Scratch"));

        Assert.True(resolved.IsSuccess, resolved.Message);
        Assert.Equal(5, resolved.Value);
    }

    [Fact]
    public void ValidatorAcceptsIncludeOfficialEsdWithoutNetworkTestBeforeFormat()
    {
        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.IncludeOfficialEsd },
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
        };

        var result = WinPeConfigValidator.Validate(config);
        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Message)));
    }

    [Fact]
    public async Task StagerCopiesOfficialEsdOutsideBootWimVerifiesHashAndWritesLocalMediaConfig()
    {
        var fs = new MemoryBuildFs();
        const string kits = @"C:\ADK";
        const string output = @"C:\Work\staging";
        const string esdSource = @"C:\Cache\install.esd";
        var esdBytes = Encoding.UTF8.GetBytes("official-windows-esd-payload");
        var esdSha256 = Convert.ToHexString(SHA256.HashData(esdBytes)).ToLowerInvariant();

        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media\EFI\Boot\bootx64.efi", [1, 2]);
        fs.AddFile(@"C:\Work\boot.wim", [9, 9]);
        fs.AddFile(esdSource, esdBytes);

        var config = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.IncludeOfficialEsd,
                Download = new WinPeDownloadImageConfig { EditionId = "Enterprise" },
            },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
        };
        var env = new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready,
            kits,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, "x", "10.1", null),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, "x", "10.1", null),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, "x", "10.1", null),
            WinPeRequiredVersions.AdkAndWinPeVersion,
            null);

        var stager = new WinPeAutonomousMediaStager(fs);
        var result = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            env,
            config,
            @"C:\Work\boot.wim",
            output,
            LocalImageSourcePath: esdSource,
            OfficialImageExpectedHash: esdSha256));

        Assert.True(result.IsSuccess, result.Message);
        Assert.True(fs.FileExists($@"{output}\sources\install.esd"));

        var bootList = fs.ReadAllText($@"{output}\{WinPeAutonomousMediaStager.BootFilesListFileName}");
        Assert.DoesNotContain("install.esd", bootList, StringComparison.OrdinalIgnoreCase);

        var stagedConfigJson = fs.ReadAllText($@"{output}\{ProvisioningMediaLayout.WinPeConfigRelativePath}");
        var stagedConfig = WinPeConfigSerializer.DeserializeConfig(stagedConfigJson).Value!;
        Assert.Equal(WinPeImageSource.LocalMedia, stagedConfig.Image.Source);
        Assert.Equal("install.esd", stagedConfig.Image.Local.FileName);
        Assert.Equal("Enterprise", stagedConfig.Image.Local.EditionId);
        Assert.Null(stagedConfig.Image.Local.EditionIndex);
        Assert.Equal(esdSha256, stagedConfig.Image.Local.ExpectedSha256);

        // Hash divergente deve falhar e remover o install.esd gravado na mídia.
        var bad = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            env,
            config,
            @"C:\Work\boot.wim",
            output,
            LocalImageSourcePath: esdSource,
            OfficialImageExpectedHash: new string('0', 64)));

        Assert.False(bad.IsSuccess);
        Assert.Equal(OperationErrorCode.HashMismatch, bad.ErrorCode);
        Assert.False(fs.FileExists($@"{output}\sources\install.esd"));
    }

    [Fact]
    public async Task GeneratorRejectsFat32For4GbOrLargerFolderAndIsoAndSmallUsbBeforeBootBuild()
    {
        var fs = new MemoryBuildFs();
        const string kits = @"C:\ADK";
        const string esdSource = @"C:\Cache\big.esd";
        const string agentExe = @"C:\App\winpe-agent.exe";
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe", [1]);
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim", [1]);
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media\EFI\Boot\bootx64.efi", [1]);
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe", [1]);
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\etfsboot.com", [1]);
        fs.AddFile($@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\efisys.bin", [1]);
        fs.AddFile(agentExe, [1]);
        fs.AddSizedFile(esdSource, 5L * 1024 * 1024 * 1024);

        var env = new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready,
            kits,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, $@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe", "10.1", null),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, $@"{kits}\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim", "10.1", null),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, $@"{kits}\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg\oscdimg.exe", "10.1", null),
            WinPeRequiredVersions.AdkAndWinPeVersion,
            null);

        var bootBuilt = false;
        var generator = new WinPeAutonomousMediaGenerator(
            new FixedEnvDetector(env),
            new SpyBootBuilder(() => bootBuilt = true),
            new WinPeAutonomousMediaStager(fs),
            new UnusedIsoBuilder(),
            new FakeUsbCreator(),
            new ElevatedEnv(),
            () => agentExe,
            fs,
            new MemoryWorkRoot(),
            volumeProbe: path => path.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase)
                ? (100L * 1024 * 1024 * 1024, "FAT32")
                : (100L * 1024 * 1024 * 1024, "NTFS"));

        var folderConfig = new WinPeAutonomousConfig
        {
            Image = new WinPeImageConfig { Source = WinPeImageSource.IncludeOfficialEsd },
            AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            Network = new WinPeNetworkConfig { TestBeforeFormat = false },
            WinPe = new WinPeImageBuildConfig { OutputTarget = WinPeOutputTarget.Folder },
        };

        var folderRes = await generator.GenerateAsync(new WinPeAutonomousMediaGenerationRequest
        {
            Config = folderConfig,
            LocalImageSourcePath = esdSource,
            Folder = new WinPeFolderTarget { OutputDirectory = @"E:\WinPE" },
        });
        Assert.False(folderRes.IsSuccess);
        Assert.Contains("FAT32", folderRes.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(bootBuilt);

        var isoRes = await generator.GenerateAsync(new WinPeAutonomousMediaGenerationRequest
        {
            Config = folderConfig with { WinPe = folderConfig.WinPe with { OutputTarget = WinPeOutputTarget.Iso } },
            LocalImageSourcePath = esdSource,
            Iso = new WinPeIsoTarget { OutputIsoPath = @"E:\winpe.iso" },
        });
        Assert.False(isoRes.IsSuccess);
        Assert.Contains("FAT32", isoRes.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(bootBuilt);

        var usbRes = await generator.GenerateAsync(new WinPeAutonomousMediaGenerationRequest
        {
            Config = folderConfig with { WinPe = folderConfig.WinPe with { OutputTarget = WinPeOutputTarget.UsbDualPartition } },
            LocalImageSourcePath = esdSource,
            Usb = new WinPeUsbTarget
            {
                DiskNumber = 2,
                ExpectedModel = "USB Stick",
                ExpectedSerial = "123",
                ExpectedSizeBytes = 7_000_000_000L, // < 2 GiB FAT32 + 5 GiB ESD
                ConfirmErase = true,
            },
        });
        Assert.False(usbRes.IsSuccess);
        Assert.Contains("pendrive", usbRes.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(bootBuilt);
    }

    [Fact]
    public void CacheServiceTracksStatsAndClearsRegularFiles()
    {
        var cacheDir = Path.Combine(_tempDir, "cache");
        var releaseDir = WindowsImageCacheService.GetReleaseDirectory(cacheDir, "win11-26h2");
        Directory.CreateDirectory(releaseDir);
        File.WriteAllBytes(Path.Combine(releaseDir, "win_pt-br.esd"), new byte[1024]);

        var stats = WindowsImageCacheService.GetStats(cacheDir);
        Assert.Equal(1, stats.FileCount);
        Assert.Equal(1024, stats.TotalBytes);
        Assert.NotNull(WindowsImageCacheService.FindCachedImage(cacheDir, "win11-26h2", "pt-br"));

        var cleared = WindowsImageCacheService.Clear(cacheDir);
        Assert.True(cleared.IsSuccess);
        Assert.Equal(0, WindowsImageCacheService.GetStats(cacheDir).FileCount);
    }

    private sealed class FakeEsdDismRunner : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            var indexArg = options.Arguments.FirstOrDefault(a => a.StartsWith("/Index:", StringComparison.OrdinalIgnoreCase));
            var output = indexArg switch
            {
                null => """
                    Index : 1
                    Name : Windows Setup Media

                    Index : 2
                    Name : Microsoft Windows PE (amd64)

                    Index : 3
                    Name : Microsoft Windows Setup (amd64)

                    Index : 4
                    Name : Windows 11 Home

                    Index : 5
                    Name : Windows 11 Pro
                    """,
                "/Index:1" or "/Index:2" or "/Index:3" => """
                    Name : Windows Setup
                    Languages :
                        pt-BR (Default)
                    """,
                "/Index:4" => """
                    Name : Windows 11 Home
                    Edition : Core
                    Languages :
                        pt-BR (Default)
                    """,
                "/Index:5" => """
                    Name : Windows 11 Pro
                    Edition : Professional
                    Languages :
                        pt-BR (Default)
                    """,
                _ => string.Empty,
            };

            return Task.FromResult(new ProcessRunResult(0, output, string.Empty, false));
        }
    }

    private sealed class FixedEnvDetector(WinPeEnvironmentStatus status) : IWinPeEnvironmentDetector
    {
        public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default) => Task.FromResult(status);
    }

    private sealed class SpyBootBuilder(Action onBuild) : IWinPeBootImageBuilder
    {
        public Task<OperationResult<WinPeBootImageBuildResult>> BuildAsync(
            WinPeBootImageBuildRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            onBuild();
            return Task.FromResult(OperationResults.Fail<WinPeBootImageBuildResult>(OperationErrorCode.Unknown, "should not build"));
        }

        public Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsAsync(
            WinPeEnvironmentStatus environment, string workDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<string>>([]));
    }

    private sealed class UnusedIsoBuilder : IWinPeAutonomousIsoBuilder
    {
        public Task<OperationResult<WinPeAutonomousIsoBuildResult>> BuildAsync(
            WinPeAutonomousIsoBuildRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeUsbCreator : IWinPeUsbMediaCreator
    {
        public Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(
            bool allowLargeDisk = false, string? mediaDirectory = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok<IReadOnlyList<WinPeUsbDiskCandidate>>(
                [new WinPeUsbDiskCandidate(2, "USB Stick", "123", 7_000_000_000L, WinPeStorageBusType.Usb, true, [], true, [], null)]));

        public Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(
            WinPeUsbMediaCreationRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class ElevatedEnv : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? explicitPhase = null) =>
            new(explicitPhase ?? ExecutionPhase.Interactive, PrivilegeLevel.Administrator, true, "x64");
    }

    private sealed class MemoryWorkRoot : IWinPeProtectedWorkRoot
    {
        public string WorkRootDirectory => @"C:\ProgramData\WinProvision-WinPeWork";
        public OperationResult<IDisposable> AcquireExclusiveUse() => OperationResults.Ok<IDisposable>(new DummyLease());
        public OperationResult<WinPeProtectedWorkSession> PrepareRunSession() =>
            OperationResults.Ok(new WinPeProtectedWorkSession(
                @"C:\ProgramData\WinProvision-WinPeWork",
                @"C:\ProgramData\WinProvision-WinPeWork\run1",
                @"C:\ProgramData\WinProvision-WinPeWork\run1\boot",
                @"C:\ProgramData\WinProvision-WinPeWork\run1\stage",
                @"C:\ProgramData\WinProvision-WinPeWork\cache"));
        public IReadOnlyList<string> EnumeratePreviousRunDirectories(string? excludeRunDirectory = null) => [];
        private sealed class DummyLease : IDisposable { public void Dispose() { } }
    }

    private sealed class MemoryBuildFs : IWinPeBuildFileSystem
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

        public void AddFile(string path, byte[] data)
        {
            _files[path] = data;
            _sizes[path] = data.Length;
            AddParents(path);
        }

        public void AddSizedFile(string path, long size)
        {
            _files[path] = [1];
            _sizes[path] = size;
            AddParents(path);
        }

        private void AddParents(string path)
        {
            var dir = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(dir))
            {
                _dirs.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }

        public bool FileExists(string path) => _files.ContainsKey(path);
        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public bool IsReparsePoint(string path) => false;
        public bool IsDirectoryEmpty(string path) => !_files.Keys.Any(f => f.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));
        public long GetFileLength(string path) => _sizes[path];
        public void CreateDirectory(string path) => _dirs.Add(Path.TrimEndingDirectorySeparator(path));
        public void DeleteDirectory(string path, bool recursive) => _dirs.Remove(path);
        public void DeleteFile(string path) { _files.Remove(path); _sizes.Remove(path); }
        public IReadOnlyList<string> EnumerateFiles(string directoryPath, bool recursive = false)
        {
            var prefix = Path.TrimEndingDirectorySeparator(directoryPath) + "\\";
            return [.. _files.Keys.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (recursive || !f[prefix.Length..].Contains('\\')))];
        }
        public IReadOnlyList<string> EnumerateDirectories(string directoryPath)
        {
            var prefix = Path.TrimEndingDirectorySeparator(directoryPath) + "\\";
            return [.. _dirs.Where(d => d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !d[prefix.Length..].Contains('\\'))];
        }
        public Task CopyFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default)
        {
            AddFile(destinationPath, _files[sourcePath]);
            return Task.CompletedTask;
        }
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite) { AddFile(destinationPath, _files[sourcePath]); DeleteFile(sourcePath); }
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(_files[path]);
        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) { AddFile(path, content.ToArray()); return Task.CompletedTask; }
        public Task WriteAllTextAsync(string path, string content, Encoding encoding, CancellationToken cancellationToken = default) { AddFile(path, encoding.GetBytes(content)); return Task.CompletedTask; }
        public Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Convert.ToHexString(SHA256.HashData(_files[path])).ToLowerInvariant());
        public string ReadAllText(string path) => Encoding.UTF8.GetString(_files[path]);
    }
}
