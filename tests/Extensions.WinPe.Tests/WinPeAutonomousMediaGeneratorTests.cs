using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeAutonomousMediaGeneratorTests
{
    private const string KitsRoot = @"C:\ADK";
    private const string DismPath = @"C:\ADK\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string WinPeWimPath = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";
    private const string OscdimgDir = @"C:\ADK\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg";
    private const string AdkUefiBoot = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\Media\EFI\Boot\bootx64.efi";
    private const string AgentPath = @"C:\App\winpe-agent.exe";
    private const string AnswerPath = @"C:\Inputs\autounattend.xml";

    private const string ValidAnswerXml =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" />
          </settings>
        </unattend>
        """;

    [Fact]
    public async Task GenerateAsync_IsoTarget_UsesProtectedWorkRootReportsMonotonicProgressAndCleansUpRunDir()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var stager = new FakeMediaStager(fs);
        var isoBuilder = new FakeIsoBuilder();
        var usbCreator = new FakeUsbCreator();
        var generator = CreateGenerator(fs, bootBuilder, stager, isoBuilder, usbCreator, workRoot: workRoot);

        var reported = new List<OperationProgress>();
        var progress = new SyncProgress(reported.Add);

        var request = CreateRequest(WinPeOutputTarget.Iso);
        var result = await generator.GenerateAsync(request, progress);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(WinPeOutputTarget.Iso, result.Value.Target);
        Assert.Equal(@"C:\Out\winpe.iso", result.Value.OutputIsoPath);
        Assert.Equal(4096, result.Value.OutputIsoSizeBytes);
        Assert.Equal(1, bootBuilder.Calls);
        Assert.Equal(1, stager.Calls);
        Assert.Equal(1, isoBuilder.Calls);
        Assert.Equal(0, usbCreator.CreateCalls);

        // Boot work, template cache e staging ocorreram na raiz protegida.
        Assert.StartsWith(workRoot.WorkRootDirectory, bootBuilder.LastWorkDir!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(workRoot.WorkRootDirectory, bootBuilder.LastTemplateCacheDir!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(workRoot.WorkRootDirectory, stager.LastOutputDir!, StringComparison.OrdinalIgnoreCase);

        // Subpasta da execução removida ao final.
        Assert.False(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));

        // Progresso geral único de 0..100, monotônico.
        var percentages = reported.Where(p => p.Percentage.HasValue).Select(p => p.Percentage!.Value).ToList();
        Assert.NotEmpty(percentages);
        Assert.Equal(100, percentages[^1]);
        for (var i = 1; i < percentages.Count; i++)
            Assert.True(percentages[i] >= percentages[i - 1], $"Progresso regrediu: {percentages[i - 1]} -> {percentages[i]}");
    }

    [Fact]
    public async Task GenerateAsync_UsbTarget_PreValidatesUsbAndRunsUsbCreation()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var stager = new FakeMediaStager(fs);
        var isoBuilder = new FakeIsoBuilder();
        var usbCreator = new FakeUsbCreator
        {
            Candidates =
            [
                new WinPeUsbDiskCandidate(2, "SanDisk Ultra", "SN-123", 32_000_000_000, WinPeStorageBusType.Usb, true, ["E:\\"], true, [], null),
            ],
        };
        var generator = CreateGenerator(fs, bootBuilder, stager, isoBuilder, usbCreator, workRoot: workRoot);

        var request = CreateRequest(WinPeOutputTarget.UsbDualPartition);
        var result = await generator.GenerateAsync(request);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(WinPeOutputTarget.UsbDualPartition, result.Value.Target);
        Assert.Equal(2, result.Value.UsbDiskNumber);
        Assert.Equal("Z:\\", result.Value.UsbFat32VolumeRoot);
        Assert.Equal("Y:\\", result.Value.UsbNtfsVolumeRoot);
        Assert.Equal(1, usbCreator.ListCalls);
        Assert.Equal(1, bootBuilder.Calls);
        Assert.Equal(1, stager.Calls);
        Assert.Equal(1, usbCreator.CreateCalls);
        Assert.Equal(0, isoBuilder.Calls);
        Assert.False(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));
    }

    [Fact]
    public async Task GenerateAsync_UsbTarget_WhenUsbIsIneligibleOrIdentityMismatches_FailsBeforeBootImageBuildAndCleansUp()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var stager = new FakeMediaStager(fs);
        var isoBuilder = new FakeIsoBuilder();
        var usbCreator = new FakeUsbCreator
        {
            Candidates =
            [
                new WinPeUsbDiskCandidate(2, "Outro Modelo", "SN-123", 32_000_000_000, WinPeStorageBusType.Usb, true, ["E:\\"], true, [], null),
            ],
        };
        var generator = CreateGenerator(fs, bootBuilder, stager, isoBuilder, usbCreator, workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.UsbDualPartition));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(1, usbCreator.ListCalls);
        Assert.Equal(0, bootBuilder.Calls);
        Assert.Equal(0, stager.Calls);
        Assert.Equal(0, usbCreator.CreateCalls);
        Assert.False(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));
    }

    [Fact]
    public async Task GenerateAsync_FolderTarget_StagesInProtectedDirThenCopiesToUserFolderAndCleansUpRunDir()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var stager = new FakeMediaStager(fs);
        var isoBuilder = new FakeIsoBuilder();
        var usbCreator = new FakeUsbCreator();
        var generator = CreateGenerator(fs, bootBuilder, stager, isoBuilder, usbCreator, workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Folder));

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(@"C:\Out\WinPeFolder", result.Value!.OutputFolderPath);
        // Stager rodou no staging protegido, não na pasta do usuário!
        Assert.StartsWith(workRoot.WorkRootDirectory, stager.LastOutputDir!, StringComparison.OrdinalIgnoreCase);
        // Arquivos copiados para a pasta escolhida pelo usuário:
        Assert.True(fs.FileExists(@"C:\Out\WinPeFolder\sources\boot.wim"));
        Assert.True(fs.FileExists(@"C:\Out\WinPeFolder\WinProvision\WinPE\winpe-config.json"));
        Assert.True(fs.FileExists(@"C:\Out\WinPeFolder\WinProvision\WinPE\winpe-manifest.json"));
        Assert.True(fs.FileExists($@"C:\Out\WinPeFolder\{WinPeAutonomousMediaStager.MediaMarkerFileName}"));
        // Subpasta protegida da execução foi removida ao final:
        Assert.False(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));
        Assert.Equal(0, isoBuilder.Calls);
        Assert.Equal(0, usbCreator.CreateCalls);
    }

    [Fact]
    public async Task GenerateAsync_WhenFailureOrCancellationOccurs_CleansUpRunDirectory()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs) { FailBuild = true };
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.False(result.IsSuccess);
        Assert.False(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));
    }

    [Fact]
    public async Task GenerateAsync_WhenDismLeavesStuckMount_PreservesRunDirectoryAndReportsInError()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs)
        {
            FailBuild = true,
            FailOrphanCleanup = true,
        };
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.False(result.IsSuccess);
        Assert.Contains("montagem presa", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(workRoot.LastSession!.RunDirectory, result.Message, StringComparison.OrdinalIgnoreCase);
        // Pasta preservada de propósito para não corromper montagem presa do DISM.
        Assert.True(fs.DirectoryExists(workRoot.LastSession.RunDirectory));
    }

    [Fact]
    public async Task GenerateAsync_WhenMediaIsReadyButCleanupFails_SucceedsWithWarning()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var bootBuilder = new FakeBootImageBuilder(fs) { FailOrphanCleanup = true };
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains(result.Value!.Warnings, w => w.Contains(workRoot.LastSession!.RunDirectory, StringComparison.OrdinalIgnoreCase));
        Assert.True(fs.DirectoryExists(workRoot.LastSession!.RunDirectory));
    }

    [Fact]
    public async Task GenerateAsync_WhenAnotherGenerationIsRunning_LeavesItsFolderAlone()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs) { Busy = true };
        var otherRunFile = Path.Combine(workRoot.WorkRootDirectory, "outra", "boot-work", WinPeBootImageBuilder.WorkMarkerFileName);
        fs.AddTextFile(otherRunFile, "marker");
        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.False(result.IsSuccess);
        Assert.Equal(0, bootBuilder.Calls);
        Assert.Empty(bootBuilder.CleanedWorkDirs);
        Assert.True(fs.FileExists(otherRunFile));
    }

    [Fact]
    public async Task GenerateAsync_WhenLocalImageWouldOverwriteBootWim_FailsBeforeBootImageBuild()
    {
        var fs = CreateBaseFs();
        fs.AddFile(@"C:\Images\win11.wim", [1, 2, 3]);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator());
        var request = CreateRequest(WinPeOutputTarget.Iso);
        request.LocalImageSourcePath = @"C:\Images\win11.wim";
        request.Config = request.Config with
        {
            Image = new WinPeImageConfig
            {
                Source = WinPeImageSource.LocalMedia,
                Local = new WinPeLocalImageConfig { FileName = "boot.wim" },
            },
        };

        var result = await generator.GenerateAsync(request);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, bootBuilder.Calls);
    }

    [Fact]
    public async Task GenerateAsync_ReleasesExclusiveUseOnSuccessAndFailure()
    {
        foreach (var failBuild in new[] { false, true })
        {
            var fs = CreateBaseFs();
            var workRoot = new FakeProtectedWorkRoot(fs);
            var generator = CreateGenerator(fs, new FakeBootImageBuilder(fs) { FailBuild = failBuild }, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

            await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

            Assert.Equal(1, workRoot.ReleaseCalls);
        }
    }

    [Fact]
    public async Task GenerateAsync_CleansUpPreviousRunsIncludingOrphanDismMounts()
    {
        var fs = CreateBaseFs();
        var workRoot = new FakeProtectedWorkRoot(fs);
        var oldCleanRun = Path.Combine(workRoot.WorkRootDirectory, "old-run-1");
        var oldCleanBootWork = Path.Combine(oldCleanRun, "boot-work");
        fs.AddTextFile(Path.Combine(oldCleanBootWork, WinPeBootImageBuilder.WorkMarkerFileName), "marker");
        fs.AddTextFile(Path.Combine(oldCleanRun, "sobra.txt"), "old");

        var oldJunctionRun = Path.Combine(workRoot.WorkRootDirectory, "old-junction");
        const string victimFile = @"C:\Victim\keep.txt";
        fs.AddTextFile(victimFile, "intacto");
        fs.AddDirectoryReparsePoint(oldJunctionRun, @"C:\Victim");

        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(), workRoot: workRoot);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.True(result.IsSuccess, result.Message);
        Assert.False(fs.DirectoryExists(oldCleanRun));
        Assert.False(fs.DirectoryExists(oldJunctionRun));
        Assert.True(fs.FileExists(victimFile));
        Assert.Contains(oldCleanBootWork, bootBuilder.CleanedWorkDirs, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GenerateAsync_WhenNotElevated_ReturnsElevationRequiredBeforeAnyWork()
    {
        var fs = CreateBaseFs();
        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator(),
            privilege: PrivilegeLevel.StandardUser);

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Equal(0, bootBuilder.Calls);
    }

    [Fact]
    public async Task GenerateAsync_WhenPeAgentMissing_FailsBeforeBootImageBuild()
    {
        var fs = CreateBaseFs();
        fs.DeleteFile(AgentPath);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator());

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.PackageNotFound, result.ErrorCode);
        Assert.Equal(0, bootBuilder.Calls);
    }

    [Fact]
    public async Task GenerateAsync_WhenAnswerFileHasWindowsPeRunSynchronousCommand_FailsBeforeBootImageBuild()
    {
        var fs = CreateBaseFs();
        fs.AddTextFile(AnswerPath,
            """
            <?xml version="1.0" encoding="utf-8"?>
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup">
                  <RunSynchronous>
                    <RunSynchronousCommand wcm:action="add" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                      <Order>1</Order>
                      <Path>cmd /c echo oi</Path>
                    </RunSynchronousCommand>
                  </RunSynchronous>
                </component>
              </settings>
            </unattend>
            """);

        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator());

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, bootBuilder.Calls);
    }

    [Theory]
    [InlineData("Users", null, false)]
    [InlineData("Administrators", "Beltrano", false)]
    [InlineData("Administrators", "Fulano", true)]
    [InlineData("Administrators;Power Users", "Administrator", true)]
    [InlineData("Administrators", null, true)]
    public async Task GenerateAsync_RequiresTheFirstAndTheAutoLogonAccountsToBeAdministrators(string firstGroup, string? autoLogon, bool accepted)
    {
        var logon = autoLogon is null ? "" : $"<AutoLogon><Enabled>true</Enabled><Username>{autoLogon}</Username></AutoLogon>";
        var fs = CreateBaseFs();
        fs.AddTextFile(AnswerPath,
            $"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup">
                  <UserAccounts><LocalAccounts>
                    <LocalAccount><Name>Fulano</Name><Group>{firstGroup}</Group></LocalAccount>
                    <LocalAccount><Name>Beltrano</Name><Group>Users</Group></LocalAccount>
                  </LocalAccounts></UserAccounts>
                  {logon}
                </component>
              </settings>
            </unattend>
            """);
        var bootBuilder = new FakeBootImageBuilder(fs);
        var generator = CreateGenerator(fs, bootBuilder, new FakeMediaStager(fs), new FakeIsoBuilder(), new FakeUsbCreator());

        // A exigência é do WinProvision: só vale quando há pasta App para preparar o computador.
        fs.CreateDirectory(AppFolder);
        fs.AddTextFile(AppFolder + @"\WinProvision.Store-9.9.9-x64.msi", "msi");

        var withoutApp = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso));
        Assert.True(withoutApp.IsSuccess, withoutApp.Message);
        var calls = bootBuilder.Calls;

        var result = await generator.GenerateAsync(CreateRequest(WinPeOutputTarget.Iso) with { BootstrapSourceDirectory = AppFolder });

        Assert.True(result.IsSuccess == accepted, result.Message);
        if (!accepted)
        {
            Assert.Contains("não é administradora", result.Message, StringComparison.Ordinal);
            Assert.Equal(calls, bootBuilder.Calls);
        }
    }

    private const string AppFolder = @"C:\Source\App";

    private static WinPeAutonomousMediaGenerator CreateGenerator(
        FakeBuildFileSystem fs,
        IWinPeBootImageBuilder bootBuilder,
        IWinPeAutonomousMediaStager stager,
        IWinPeAutonomousIsoBuilder isoBuilder,
        IWinPeUsbMediaCreator usbCreator,
        PrivilegeLevel privilege = PrivilegeLevel.Administrator,
        IWinPeProtectedWorkRoot? workRoot = null) =>
        new(
            new FakeDetector(),
            bootBuilder,
            stager,
            isoBuilder,
            usbCreator,
            new FakeExecutionEnvironment(privilege),
            () => AgentPath,
            fs,
            workRoot ?? new FakeProtectedWorkRoot(fs));

    private static FakeBuildFileSystem CreateBaseFs()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(DismPath, [1]);
        fs.AddFile(WinPeWimPath, [1]);
        fs.AddFile(AdkUefiBoot, [1]);
        fs.AddFile(Path.Combine(OscdimgDir, "oscdimg.exe"), [1]);
        fs.AddFile(Path.Combine(OscdimgDir, "etfsboot.com"), [1]);
        fs.AddFile(Path.Combine(OscdimgDir, "efisys.bin"), [1]);
        fs.AddFile(Path.Combine(OscdimgDir, "efisys_noprompt.bin"), [1]);
        fs.AddFile(AgentPath, [1, 2, 3]);
        fs.AddTextFile(AnswerPath, ValidAnswerXml);
        return fs;
    }

    private static WinPeAutonomousMediaGenerationRequest CreateRequest(WinPeOutputTarget target) =>
        new()
        {
            Config = new WinPeAutonomousConfig
            {
                WinPe = new WinPeImageBuildConfig { OutputTarget = target },
            },
            AnswerFileSourcePath = AnswerPath,
            Iso = target == WinPeOutputTarget.Iso
                ? new WinPeIsoTarget { OutputIsoPath = @"C:\Out\winpe.iso", BootWithoutPrompt = true }
                : null,
            Usb = target == WinPeOutputTarget.UsbDualPartition
                ? new WinPeUsbTarget
                {
                    DiskNumber = 2,
                    ExpectedModel = "SanDisk Ultra",
                    ExpectedSerial = "SN-123",
                    ExpectedSizeBytes = 32_000_000_000,
                    ConfirmErase = true,
                }
                : null,
            Folder = target == WinPeOutputTarget.Folder
                ? new WinPeFolderTarget { OutputDirectory = @"C:\Out\WinPeFolder" }
                : null,
        };

    private sealed class SyncProgress(Action<OperationProgress> onReport) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => onReport(value);
    }

    private sealed class FakeExecutionEnvironment(PrivilegeLevel privilege) : IExecutionEnvironment
    {
        public ExecutionContextInfo GetCurrent(ExecutionPhase? explicitPhase = null) =>
            new(ExecutionPhase.Interactive, privilege, true, "x64");
    }

    internal sealed class FakeProtectedWorkRoot(FakeBuildFileSystem fs) : IWinPeProtectedWorkRoot
    {
        public string WorkRootDirectory { get; } = @"C:\ProgramData\WinProvision-WinPeWork";
        public WinPeProtectedWorkSession? LastSession { get; private set; }
        public OperationResult<WinPeProtectedWorkSession>? ForcedFailure { get; init; }
        public bool Busy { get; init; }
        public int ReleaseCalls { get; private set; }

        public OperationResult<IDisposable> AcquireExclusiveUse() =>
            Busy
                ? OperationResults.Fail<IDisposable>(OperationErrorCode.Unknown, "Outra geração em andamento.")
                : OperationResults.Ok<IDisposable>(new Releaser(this));

        private sealed class Releaser(FakeProtectedWorkRoot owner) : IDisposable
        {
            public void Dispose() => owner.ReleaseCalls++;
        }

        public OperationResult<WinPeProtectedWorkSession> PrepareRunSession()
        {
            if (ForcedFailure is not null)
                return ForcedFailure;

            if (fs.IsReparsePoint(WorkRootDirectory))
                return OperationResults.Fail<WinPeProtectedWorkSession>(OperationErrorCode.InvalidArgument, "Raiz protegida é reparse point.");

            fs.CreateDirectory(WorkRootDirectory);
            var cacheDir = Path.Combine(WorkRootDirectory, "template-cache");
            var runDir = Path.Combine(WorkRootDirectory, Guid.NewGuid().ToString("N"));
            var bootWork = Path.Combine(runDir, "boot-work");
            var staging = Path.Combine(runDir, "staging");
            fs.CreateDirectory(cacheDir);
            fs.CreateDirectory(bootWork);
            fs.CreateDirectory(staging);

            LastSession = new WinPeProtectedWorkSession(WorkRootDirectory, runDir, bootWork, staging, cacheDir);
            return OperationResults.Ok(LastSession);
        }

        public IReadOnlyList<string> EnumeratePreviousRunDirectories(string? excludeRunDirectory = null)
        {
            if (!fs.DirectoryExists(WorkRootDirectory))
                return [];

            var cacheDir = Path.Combine(WorkRootDirectory, "template-cache");
            return fs.EnumerateDirectories(WorkRootDirectory)
                .Where(d => !string.Equals(d, cacheDir, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d, excludeRunDirectory, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    private sealed class FakeDetector : IWinPeEnvironmentDetector
    {
        public Task<WinPeEnvironmentStatus> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WinPeEnvironmentStatus(
                WinPeEnvironmentHealth.Ready,
                KitsRoot,
                new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, DismPath, WinPeRequiredVersions.AdkAndWinPeVersion),
                new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, WinPeWimPath, WinPeRequiredVersions.AdkAndWinPeVersion),
                new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, Path.Combine(OscdimgDir, "oscdimg.exe"), WinPeRequiredVersions.AdkAndWinPeVersion),
                WinPeRequiredVersions.AdkAndWinPeVersion));
    }

    private sealed class FakeBootImageBuilder(FakeBuildFileSystem fs) : IWinPeBootImageBuilder
    {
        public int Calls { get; private set; }
        public string? LastWorkDir { get; private set; }
        public string? LastTemplateCacheDir { get; private set; }
        public IReadOnlyList<string>? LastDriverDirs { get; private set; }
        public List<string> CleanedWorkDirs { get; } = [];
        public bool FailBuild { get; init; }
        public bool FailOrphanCleanup { get; init; }

        public Task<OperationResult<WinPeBootImageBuildResult>> BuildAsync(
            WinPeBootImageBuildRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastWorkDir = request.WorkDirectory;
            LastTemplateCacheDir = request.TemplateCacheDirectory;
            LastDriverDirs = request.DriverDirectories;
            fs.AddTextFile(Path.Combine(request.WorkDirectory, WinPeBootImageBuilder.WorkMarkerFileName), "marker");

            if (FailBuild)
                return Task.FromResult(OperationResults.Fail<WinPeBootImageBuildResult>(OperationErrorCode.ProcessNonZeroExit, "Erro simulado DISM"));

            progress?.Report(new OperationProgress("winpe.mount", 20, "Montando"));
            progress?.Report(new OperationProgress("winpe.done", 100, "Pronto"));
            fs.AddFile(request.OutputBootWimPath, [1, 2, 3, 4]);
            return Task.FromResult(OperationResults.Ok(new WinPeBootImageBuildResult(
                request.OutputBootWimPath, 4, [], [], false, true, [], [])));
        }

        public Task<OperationResult<IReadOnlyList<string>>> CleanupOrphanMountsAsync(
            WinPeEnvironmentStatus environment,
            string workDirectory,
            CancellationToken cancellationToken = default)
        {
            CleanedWorkDirs.Add(workDirectory);
            if (FailOrphanCleanup)
                return Task.FromResult(OperationResults.Fail<IReadOnlyList<string>>(OperationErrorCode.ProcessNonZeroExit, "DISM não conseguiu desmontar."));

            return Task.FromResult(OperationResults.Ok<IReadOnlyList<string>>([]));
        }
    }

    private sealed class FakeMediaStager(FakeBuildFileSystem fs) : IWinPeAutonomousMediaStager
    {
        public int Calls { get; private set; }
        public string? LastOutputDir { get; private set; }

        public Task<OperationResult<WinPeAutonomousMediaStageResult>> StageAsync(
            WinPeAutonomousMediaStageRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastOutputDir = request.OutputDirectory;
            progress?.Report(new OperationProgress("media.adk", 50, "Staging"));
            progress?.Report(new OperationProgress("media.done", 100, "Staging ok"));

            var bootWim = Path.Combine(request.OutputDirectory, "sources", "boot.wim");
            var config = Path.Combine(request.OutputDirectory, "WinProvision", "WinPE", "winpe-config.json");
            var manifest = Path.Combine(request.OutputDirectory, "WinProvision", "WinPE", "winpe-manifest.json");
            var answer = Path.Combine(request.OutputDirectory, "WinProvision", "Unattend", "autounattend.xml");
            fs.AddTextFile(Path.Combine(request.OutputDirectory, WinPeAutonomousMediaStager.MediaMarkerFileName), "marker");
            fs.AddFile(bootWim, [1, 2, 3]);
            fs.AddTextFile(config, "{}");
            fs.AddTextFile(manifest, "{}");
            fs.AddTextFile(answer, ValidAnswerXml);

            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousMediaStageResult(
                request.OutputDirectory, bootWim, config, manifest, answer, [], [])));
        }
    }

    private sealed class FakeIsoBuilder : IWinPeAutonomousIsoBuilder
    {
        public int Calls { get; private set; }

        public Task<OperationResult<WinPeAutonomousIsoBuildResult>> BuildAsync(
            WinPeAutonomousIsoBuildRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            progress?.Report(new OperationProgress("winpe.iso", 50, "ISO"));
            progress?.Report(new OperationProgress("winpe.iso", 100, "ISO ok"));
            return Task.FromResult(OperationResults.Ok(new WinPeAutonomousIsoBuildResult(
                request.OutputIsoPath, 4096, request.BootWithoutPrompt)));
        }
    }

    private sealed class FakeUsbCreator : IWinPeUsbMediaCreator
    {
        public int ListCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public IReadOnlyList<WinPeUsbDiskCandidate> Candidates { get; init; } = [];

        public Task<OperationResult<IReadOnlyList<WinPeUsbDiskCandidate>>> ListCandidatesAsync(
            bool allowLargeDisk = false,
            string? mediaDirectory = null,
            CancellationToken cancellationToken = default)
        {
            ListCalls++;
            return Task.FromResult(OperationResults.Ok(Candidates));
        }

        public Task<OperationResult<WinPeUsbMediaCreationResult>> CreateAsync(
            WinPeUsbMediaCreationRequest request,
            IProgress<OperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CreateCalls++;
            progress?.Report(new OperationProgress("usb.copy", 50, "USB"));
            progress?.Report(new OperationProgress("usb.done", 100, "USB ok"));
            return Task.FromResult(OperationResults.Ok(new WinPeUsbMediaCreationResult(
                request.DiskNumber, "Z:\\", "Y:\\", 5, 6, 1024, [])));
        }
    }
}
