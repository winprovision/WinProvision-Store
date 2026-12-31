using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeReparsePointSecurityTests
{
    private const string KitsRoot = @"C:\ADK";
    private const string DismPath = @"C:\ADK\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string WinPeWimPath = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";
    private const string AdkMediaDir = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media";
    private const string BuiltBootWim = @"C:\Work\boot.wim";

    [Fact]
    public async Task Stager_WhenOutputDirectoryContainsJunction_DeletesOnlyLinkAndPreservesTargetFiles()
    {
        var fs = CreateStagerFs();
        const string outputDir = @"C:\MediaOut";
        const string victimDir = @"C:\VictimData";
        const string victimFile = @"C:\VictimData\importante.txt";
        var junctionInsideOutput = Path.Combine(outputDir, "armadilha");

        fs.AddTextFile(victimFile, "dados protegidos");
        fs.AddTextFile(Path.Combine(outputDir, WinPeAutonomousMediaStager.MediaMarkerFileName), "marker");
        fs.AddDirectoryReparsePoint(junctionInsideOutput, victimDir);

        var stager = new WinPeAutonomousMediaStager(fs);
        var result = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig
            {
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            },
            BootWimPath: BuiltBootWim,
            OutputDirectory: outputDir));

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(fs.DirectoryExists(junctionInsideOutput));
        Assert.False(fs.IsReparsePoint(junctionInsideOutput));
        // Alvo da junção permanece intocado!
        Assert.True(fs.DirectoryExists(victimDir));
        Assert.True(fs.FileExists(victimFile));
    }

    [Fact]
    public async Task Stager_WhenUserSourceDirectoriesContainJunctionOrFileSymlink_SkipsThemAndRecordsWarnings()
    {
        var fs = CreateStagerFs();
        const string outputDir = @"C:\MediaOut";

        // $OEM$ com arquivo normal + junção de diretório + symlink de arquivo:
        fs.AddTextFile(@"C:\SrcOem\normal.txt", "ok");
        fs.AddDirectoryReparsePoint(@"C:\SrcOem\link-dir", @"C:\SecretTarget");
        fs.AddTextFile(@"C:\SecretTarget\segredo.txt", "nao-copiar");
        fs.AddFileReparsePoint(@"C:\SrcOem\link-file.txt", "nao-copiar"u8.ToArray());

        // Drivers com arquivo normal + junção de diretório:
        fs.AddTextFile(@"C:\SrcDrivers\net\net.inf", "inf");
        fs.AddDirectoryReparsePoint(@"C:\SrcDrivers\trap", @"C:\SecretTarget");

        // Pacotes MSU como reparse point na própria raiz:
        fs.AddDirectoryReparsePoint(@"C:\SrcPackages", @"C:\SecretTarget");

        // Bootstrap com arquivo normal + symlink de arquivo:
        fs.AddTextFile(@"C:\SrcBootstrap\WinProvision.Store-2.0.0-x64.msi", "msi");
        fs.AddTextFile(@"C:\SrcBootstrap\profile.json", "{}");
        fs.AddFileReparsePoint(@"C:\SrcBootstrap\link.bin");

        var stager = new WinPeAutonomousMediaStager(fs);
        var result = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig
            {
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            },
            BootWimPath: BuiltBootWim,
            OutputDirectory: outputDir,
            OemSourceDirectory: @"C:\SrcOem",
            DriversSourceDirectory: @"C:\SrcDrivers",
            PackagesSourceDirectory: @"C:\SrcPackages",
            BootstrapSourceDirectory: @"C:\SrcBootstrap"));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);

        // Arquivos normais foram copiados:
        Assert.True(fs.FileExists($@"{outputDir}\$OEM$\normal.txt"));
        Assert.True(fs.FileExists($@"{outputDir}\$WinPEDriver$\net\net.inf"));
        Assert.True(fs.FileExists($@"{outputDir}\WinProvision\App\profile.json"));

        // Links e junções NÃO foram copiados:
        Assert.False(fs.FileExists($@"{outputDir}\$OEM$\link-file.txt"));
        Assert.False(fs.DirectoryExists($@"{outputDir}\$OEM$\link-dir"));
        Assert.False(fs.DirectoryExists($@"{outputDir}\$WinPEDriver$\trap"));
        Assert.False(fs.DirectoryExists($@"{outputDir}\$WinPEPackage$"));
        Assert.False(fs.FileExists($@"{outputDir}\WinProvision\App\link.bin"));

        // Avisos registrados para os reparse points ignorados:
        Assert.Contains(result.Value.Warnings, w => w.Contains(@"C:\SrcOem\link-dir", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Value.Warnings, w => w.Contains(@"C:\SrcOem\link-file.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Value.Warnings, w => w.Contains(@"C:\SrcDrivers\trap", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Value.Warnings, w => w.Contains(@"C:\SrcPackages", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Value.Warnings, w => w.Contains(@"C:\SrcBootstrap\link.bin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Stager_WhenOutputDirectoryItselfIsReparsePoint_Refuses()
    {
        var fs = CreateStagerFs();
        fs.AddDirectoryReparsePoint(@"C:\MediaLink", @"C:\VictimTarget");

        var stager = new WinPeAutonomousMediaStager(fs);
        var result = await stager.StageAsync(new WinPeAutonomousMediaStageRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig
            {
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
            },
            BootWimPath: BuiltBootWim,
            OutputDirectory: @"C:\MediaLink"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public void ProtectedWorkRoot_WhenRootIsReparsePoint_Refuses()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddDirectoryReparsePoint(@"C:\ProgramData\WinProvision-WinPeWork", @"C:\Attacker");

        var result = new WindowsWinPeProtectedWorkRoot(@"C:\ProgramData", fs, new FakeProtection(fs)).PrepareRunSession();

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public void ProtectedWorkRoot_DiscardsContentPrecreatedByStandardUser()
    {
        var fs = new FakeBuildFileSystem();
        var planted = @"C:\ProgramData\WinProvision-WinPeWork\template-cache\winpe-template-x.wim";
        fs.CreateDirectory(@"C:\ProgramData\WinProvision-WinPeWork");
        fs.AddFile(planted, [1]);

        var result = new WindowsWinPeProtectedWorkRoot(@"C:\ProgramData", fs, new FakeProtection(fs)).PrepareRunSession();

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(fs.FileExists(planted));
    }

    [Fact]
    public void ProtectedWorkRoot_AllowsOnlyOneGenerationAtATime()
    {
        var programData = Directory.CreateTempSubdirectory("winpe-lock-").FullName;
        try
        {
            var first = new WindowsWinPeProtectedWorkRoot(programData, protection: new RealFolderProtection());
            var second = new WindowsWinPeProtectedWorkRoot(programData, protection: new RealFolderProtection());

            var held = first.AcquireExclusiveUse();
            Assert.True(held.IsSuccess, held.Message);
            var refused = second.AcquireExclusiveUse();
            Assert.False(refused.IsSuccess);
            Assert.Contains("em andamento", refused.Message, StringComparison.Ordinal);

            held.Value!.Dispose();
            var again = second.AcquireExclusiveUse();
            Assert.True(again.IsSuccess, again.Message);
            again.Value!.Dispose();
        }
        finally
        {
            Directory.Delete(programData, recursive: true);
        }
    }

    /// <summary>Pasta real sem ACL: o teste roda sem elevação.</summary>
    private sealed class RealFolderProtection : IWinPeDirectoryProtection
    {
        public bool IsOwnedByAdministrators(string path) => Directory.Exists(path);

        public void CreateProtected(string path) => Directory.CreateDirectory(path);
    }

    private sealed class FakeProtection(FakeBuildFileSystem fs) : IWinPeDirectoryProtection
    {
        private readonly HashSet<string> _owned = new(StringComparer.OrdinalIgnoreCase);

        public bool IsOwnedByAdministrators(string path) => _owned.Contains(path);

        public void CreateProtected(string path)
        {
            fs.CreateDirectory(path);
            _owned.Add(path);
        }
    }

    [Fact]
    public async Task BootImageBuilder_WhenWorkDirectoryIsReparsePoint_RefusesWithoutRunningDism()
    {
        var fs = CreateStagerFs();
        fs.AddFile(@"C:\Build\winpe-agent.exe", [1]);
        var aria2Bytes = "aria2"u8.ToArray();
        var aria2Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(aria2Bytes)).ToLowerInvariant();
        fs.AddFile(@"C:\App\Tools\aria2\win-x64\aria2c.exe", aria2Bytes);
        fs.AddTextFile(@"C:\App\Tools\aria2\tool.json", "{}");
        fs.AddFile($@"{KitsRoot}\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\WinPE_OCs\WinPE-WMI.cab", [1]);
        fs.AddDirectoryReparsePoint(@"C:\WorkLink", @"C:\VictimWork");

        var runner = new CountingProcessRunner();
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(@"C:\App\Tools\aria2\win-x64\aria2c.exe", aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(new WinPeBootImageBuildRequest(
            Environment: CreateReadyEnvironment(),
            Config: new WinPeAutonomousConfig
            {
                WinPe = new WinPeImageBuildConfig
                {
                    OptionalComponents = [WinPeOptionalComponentIds.Wmi],
                    IncludePortugueseLangPack = false,
                    ExportCompactBootWim = false,
                },
            },
            WorkDirectory: @"C:\WorkLink",
            PeAgentExecutablePath: @"C:\Build\winpe-agent.exe",
            OutputBootWimPath: @"C:\Out\boot.wim"));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Generator_WhenFolderDestinationIsReparsePointOrProtectedRootFails_RefusesBeforeAnyStep()
    {
        var fs = CreateStagerFs();
        fs.AddFile(@"C:\App\winpe-agent.exe", [1]);
        fs.AddDirectoryReparsePoint(@"C:\Out\FolderLink", @"C:\VictimBase");

        var generator = new WinPeAutonomousMediaGenerator(
            new FakeDetector(),
            new ThrowBootBuilder(),
            new ThrowStager(),
            new ThrowIsoBuilder(),
            new ThrowUsbCreator(),
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            () => @"C:\App\winpe-agent.exe",
            fs,
            new WinPeAutonomousMediaGeneratorTests.FakeProtectedWorkRoot(fs));

        var result = await generator.GenerateAsync(new WinPeAutonomousMediaGenerationRequest
        {
            Config = new WinPeAutonomousConfig
            {
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
                WinPe = new WinPeImageBuildConfig { OutputTarget = WinPeOutputTarget.Folder },
            },
            Folder = new WinPeFolderTarget { OutputDirectory = @"C:\Out\FolderLink" },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public async Task Generator_WhenProtectedWorkRootIsReparsePoint_RefusesBeforeBootImageBuild()
    {
        var fs = CreateStagerFs();
        fs.AddFile(@"C:\App\winpe-agent.exe", [1]);
        fs.AddDirectoryReparsePoint(@"C:\ProgramData\WinProvision-WinPeWork", @"C:\Victim");

        var generator = new WinPeAutonomousMediaGenerator(
            new FakeDetector(),
            new ThrowBootBuilder(),
            new ThrowStager(),
            new ThrowIsoBuilder(),
            new ThrowUsbCreator(),
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            () => @"C:\App\winpe-agent.exe",
            fs,
            new WinPeAutonomousMediaGeneratorTests.FakeProtectedWorkRoot(fs));

        var result = await generator.GenerateAsync(new WinPeAutonomousMediaGenerationRequest
        {
            Config = new WinPeAutonomousConfig
            {
                AnswerFile = new WinPeAnswerFileConfig { Mode = WinPeAnswerFileMode.None },
                WinPe = new WinPeImageBuildConfig { OutputTarget = WinPeOutputTarget.Folder },
            },
            Folder = new WinPeFolderTarget { OutputDirectory = @"C:\Out\Folder" },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public void RealWinPeBuildFileSystem_DeleteDirectory_RemovesNestedSymlinkWithoutTouchingTargetWhenSupported()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winpe-reparse-test-{Guid.NewGuid():N}");
        var work = Path.Combine(root, "work");
        var victim = Path.Combine(root, "victim");
        var victimFile = Path.Combine(victim, "keep.txt");
        var link = Path.Combine(work, "link-to-victim");

        Directory.CreateDirectory(work);
        Directory.CreateDirectory(victim);
        File.WriteAllText(victimFile, "preserve");

        try
        {
            try
            {
                Directory.CreateSymbolicLink(link, victim);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Ambiente sem privilégio de criação de symlink (sem Developer Mode/admin): testa ao menos a remoção normal.
                RealWinPeBuildFileSystem.Instance.DeleteDirectory(work, recursive: true);
                Assert.False(Directory.Exists(work));
                Assert.True(File.Exists(victimFile));
                return;
            }

            Assert.True(RealWinPeBuildFileSystem.Instance.IsReparsePoint(link));
            RealWinPeBuildFileSystem.Instance.DeleteDirectory(work, recursive: true);

            Assert.False(Directory.Exists(work));
            Assert.True(Directory.Exists(victim));
            Assert.True(File.Exists(victimFile));
        }
        finally
        {
            if (Directory.Exists(root))
                RealWinPeBuildFileSystem.Instance.DeleteDirectory(root, recursive: true);
        }
    }

    private static FakeBuildFileSystem CreateStagerFs()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(DismPath, [1]);
        fs.AddFile(WinPeWimPath, [1]);
        fs.AddFile($@"{AdkMediaDir}\EFI\Boot\bootx64.efi", [1]);
        fs.AddFile(BuiltBootWim, [1, 2]);
        return fs;
    }

    private static WinPeEnvironmentStatus CreateReadyEnvironment() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, DismPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, WinPeWimPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, @"C:\ADK\oscdimg.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private sealed class FakeExecutionEnvironment(PrivilegeLevel privilege) : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? explicitPhase = null) =>
            new(ExecutionPhase.Interactive, privilege, true, "x64");
    }

    private sealed class FakeToolLocator(string exePath, string sha256) : IToolLocator
    {
        public Task<OperationResult<ToolLocation>> ResolveAsync(string toolName, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ToolLocation(toolName, "1.37.0", exePath, sha256)));
    }

    private sealed class CountingProcessRunner : IProcessRunner
    {
        public int Calls { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false));
        }
    }

    private sealed class FakeDetector : IWinPeEnvironmentDetector
    {
        public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateReadyEnvironment());
    }

    private sealed class ThrowBootBuilder : IWinPeBootImageBuilder
    {
        public Task<OperationResult<WinPeBootImageBuildResult>> BuildAsync(WinPeBootImageBuildRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
        public Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsAsync(WinPeEnvironmentStatus environment, string workDirectory, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
    }

    private sealed class ThrowStager : IWinPeAutonomousMediaStager
    {
        public Task<OperationResult<WinPeAutonomousMediaStageResult>> StageAsync(WinPeAutonomousMediaStageRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
    }

    private sealed class ThrowIsoBuilder : IWinPeAutonomousIsoBuilder
    {
        public Task<OperationResult<WinPeAutonomousIsoBuildResult>> BuildAsync(WinPeAutonomousIsoBuildRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
    }

    private sealed class ThrowUsbCreator : IWinPeUsbMediaCreator
    {
        public Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(bool allowLargeDisk = false, string? mediaDirectory = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
        public Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(WinPeUsbMediaCreationRequest request, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Não deveria ser chamado.");
    }
}
