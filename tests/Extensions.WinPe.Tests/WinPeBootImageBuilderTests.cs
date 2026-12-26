using WinProvision.Core.Elevation;
using System.Security.Cryptography;
using System.Text;
using WinProvision.Contracts.Execution;
using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Core.Tools;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeBootImageBuilderTests
{
    private const string KitsRoot = @"C:\ADK";
    private const string DismPath = @"C:\ADK\Assessment and Deployment Kit\Deployment Tools\amd64\DISM\dism.exe";
    private const string WinPeWimPath = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\en-us\winpe.wim";
    private const string OcsDir = @"C:\ADK\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\WinPE_OCs";
    private const string AgentExePath = @"C:\Build\winpe-agent.exe";
    private const string Aria2ExePath = @"C:\App\Tools\aria2\win-x64\aria2c.exe";
    private const string Aria2ToolJsonPath = @"C:\App\Tools\aria2\tool.json";
    private const string Aria2LicensePath = @"C:\App\Tools\aria2\LICENSE.txt";
    private const string WorkDir = @"C:\Temp\winpe-work";
    private const string OutputBootWim = @"C:\Out\boot.wim";

    [Fact]
    public async Task BuildAsync_WhenNotElevated_ReturnsElevationRequiredWithoutRunningDism()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.StandardUser),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(CreateRequest());

        Assert.Equal(OperationStatus.RequiresElevation, result.Status);
        Assert.Equal(OperationErrorCode.ElevationRequired, result.ErrorCode);
        Assert.Empty(runner.Invocations);
        Assert.False(fs.DirectoryExists(WorkDir));
    }

    [Fact]
    public async Task BuildAsync_FullFlow_InstallsOcsInDependencyOrderWithLanguagesLocaleScratchDriversToolsAndCommits()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddFile(@"C:\Drivers\net\net.inf", "inf"u8.ToArray());

        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var config = new WinPeAutonomousConfig
        {
            Locale = new WinPeLocaleConfig
            {
                Language = "pt-BR",
                Keyboard = "0416:00010416",
                TimeZone = "E. South America Standard Time",
            },
            WinPe = new WinPeImageBuildConfig
            {
                // Pede apenas StorageWMI: o catálogo precisa expandir WMI -> NetFX -> Scripting -> PowerShell -> StorageWMI.
                OptionalComponents = [WinPeOptionalComponentIds.StorageWmi],
                IncludePortugueseLangPack = true,
                ScratchSpaceMb = 512,
                ExportCompactBootWim = true,
                InjectDriversIntoBootWim = true,
            },
        };

        var result = await builder.BuildAsync(CreateRequest(config, driverDirs: [@"C:\Drivers\net"]));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(OutputBootWim, result.Value.BootWimPath);
        Assert.True(result.Value.Compacted);
        Assert.False(result.Value.UsedTemplateCache);
        Assert.Equal(
            [
                WinPeOptionalComponentIds.Wmi,
                WinPeOptionalComponentIds.NetFx,
                WinPeOptionalComponentIds.Scripting,
                WinPeOptionalComponentIds.PowerShell,
                WinPeOptionalComponentIds.StorageWmi,
            ],
            result.Value.InstalledComponents);

        // Confere a ordem exata das chamadas DISM:
        // Mount -> lp.cab -> cada OC (base, en-us, pt-br) -> Set-AllIntl -> Set-InputLocale -> Set-TimeZone -> Set-ScratchSpace -> Add-Driver -> Unmount /Commit -> Export-Image
        var addPackagePaths = runner.Invocations
            .Where(i => i.Arguments.Contains("/Add-Package"))
            .Select(i => i.Arguments.First(a => a.StartsWith("/PackagePath:", StringComparison.Ordinal))["/PackagePath:".Length..])
            .ToList();

        Assert.Equal(
            [
                $@"{OcsDir}\pt-br\lp.cab",
                $@"{OcsDir}\WinPE-WMI.cab",
                $@"{OcsDir}\en-us\WinPE-WMI_en-us.cab",
                $@"{OcsDir}\pt-br\WinPE-WMI_pt-br.cab",
                $@"{OcsDir}\WinPE-NetFX.cab",
                $@"{OcsDir}\en-us\WinPE-NetFX_en-us.cab",
                $@"{OcsDir}\pt-br\WinPE-NetFX_pt-br.cab",
                $@"{OcsDir}\WinPE-Scripting.cab",
                $@"{OcsDir}\en-us\WinPE-Scripting_en-us.cab",
                $@"{OcsDir}\pt-br\WinPE-Scripting_pt-br.cab",
                $@"{OcsDir}\WinPE-PowerShell.cab",
                $@"{OcsDir}\en-us\WinPE-PowerShell_en-us.cab",
                $@"{OcsDir}\pt-br\WinPE-PowerShell_pt-br.cab",
                $@"{OcsDir}\WinPE-StorageWMI.cab",
                $@"{OcsDir}\en-us\WinPE-StorageWMI_en-us.cab",
                $@"{OcsDir}\pt-br\WinPE-StorageWMI_pt-br.cab",
            ],
            addPackagePaths);

        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-AllIntl:pt-BR"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-InputLocale:0416:00010416"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-TimeZone:E. South America Standard Time"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-ScratchSpace:512"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Add-Driver") && i.Arguments.Contains(@"/Driver:C:\Drivers\net") && i.Arguments.Contains("/Recurse"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Unmount-Image") && i.Arguments.Contains("/Commit"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Export-Image") && i.Arguments.Contains("/Compress:max"));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Discard"));

        // Verifica arquivos copiados para a montagem antes do /Commit:
        var mountDir = Path.Combine(WorkDir, "mount");
        Assert.True(fs.FileExists(Path.Combine(mountDir, "WinProvision", "winpe-agent.exe")));
        Assert.True(fs.FileExists(Path.Combine(mountDir, "WinProvision", "Tools", "aria2", "win-x64", "aria2c.exe")));
        Assert.True(fs.FileExists(Path.Combine(mountDir, "WinProvision", "Tools", "aria2", "tool.json")));
        Assert.True(fs.FileExists(Path.Combine(mountDir, "WinProvision", "Tools", "aria2", "LICENSE.txt")));

        var startNet = fs.ReadAllText(Path.Combine(mountDir, "Windows", "System32", "startnet.cmd"));
        Assert.Contains("wpeinit", startNet);
        Assert.Contains(@"X:\WinProvision\winpe-agent.exe", startNet);
        Assert.Contains("powershell.exe", startNet);

        Assert.True(fs.FileExists(OutputBootWim));
    }

    [Theory]
    [InlineData("/Mount-Image")]
    [InlineData("/Add-Package")]
    [InlineData("/Set-ScratchSpace:512")]
    [InlineData("/Add-Driver")]
    [InlineData("/Commit")]
    public async Task BuildAsync_WhenAnyDismStepFails_AlwaysRunsDiscard(string failingToken)
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddFile(@"C:\Drivers\net\net.inf", "inf"u8.ToArray());

        var runner = new FakeProcessRunner(fs) { FailingArgument = failingToken };
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var config = new WinPeAutonomousConfig
        {
            WinPe = new WinPeImageBuildConfig
            {
                OptionalComponents = [WinPeOptionalComponentIds.Wmi],
                IncludePortugueseLangPack = false,
                ScratchSpaceMb = 512,
                ExportCompactBootWim = false,
                InjectDriversIntoBootWim = true,
            },
        };

        var result = await builder.BuildAsync(CreateRequest(config, driverDirs: [@"C:\Drivers\net"]));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Unmount-Image") && i.Arguments.Contains("/Discard"));
        Assert.False(fs.FileExists(OutputBootWim));
    }

    [Fact]
    public async Task BuildAsync_WhenCancelledMidway_AlwaysRunsDiscard()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner(fs)
        {
            OnInvocation = args =>
            {
                if (args.Contains("/Mount-Image"))
                    cts.Cancel();
            },
        };

        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => builder.BuildAsync(CreateRequest(), cancellationToken: cts.Token));

        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Unmount-Image") && i.Arguments.Contains("/Discard"));
    }

    [Fact]
    public async Task BuildAsync_WhenAria2HashDoesNotMatchPin_FailsBeforeMounting()
    {
        var (fs, _) = CreateDefaultFileSystem();
        var wrongHash = new string('a', 64);
        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, wrongHash),
            fs,
            expectedAria2Sha256: ToolPins.Official[WinPeBootImageBuilder.Aria2PinKey]);

        var result = await builder.BuildAsync(CreateRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.HashMismatch, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildAsync_WhenWorkDirectoryIsNonEmptyWithoutMarker_RefusesWithoutTouchingFiles()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var userFile = Path.Combine(WorkDir, "importante.txt");
        fs.AddTextFile(userFile, "nao apagar");

        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(CreateRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
        Assert.True(fs.FileExists(userFile));
    }

    [Fact]
    public async Task CleanupOrphanMountsAsync_DiscardsOnlyMountsInsideOwnedWorkDirectory()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddTextFile(Path.Combine(WorkDir, WinPeBootImageBuilder.WorkMarkerFileName), "marker");

        var runner = new FakeProcessRunner(fs)
        {
            MountedImageInfoOutput = $"""
                Deployment Image Servicing and Management tool
                Mounted images:

                Mount Dir : C:\OtherTool\mount
                Image File : C:\OtherTool\boot.wim
                Image Index : 1
                Status : Ok

                Mount Dir : {WorkDir}\mount
                Image File : {WorkDir}\boot.wim
                Image Index : 1
                Status : Needs Remount
                """,
        };

        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.CleanupOrphanMountsAsync(CreateReadyEnvironment(), WorkDir);

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal([$@"{WorkDir}\mount"], result.Value);

        var discardCalls = runner.Invocations
            .Where(i => i.Arguments.Contains("/Discard"))
            .ToList();
        Assert.Single(discardCalls);
        Assert.Contains($@"/MountDir:{WorkDir}\mount", discardCalls[0].Arguments);
        Assert.DoesNotContain(discardCalls, c => c.Arguments.Any(a => a.Contains(@"C:\OtherTool\mount", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task BuildAsync_WhenTemplateCacheExists_ReusesTemplateAndSkipsOcs()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = new WinPeAutonomousConfig
        {
            WinPe = new WinPeImageBuildConfig
            {
                OptionalComponents = [WinPeOptionalComponentIds.Wmi],
                IncludePortugueseLangPack = true,
                ScratchSpaceMb = 512,
                ExportCompactBootWim = false,
                InjectDriversIntoBootWim = false,
            },
        };

        var ordered = WinProvision.Extensions.WinPe.WinPeOptionalComponentsCatalog
            .ResolveInstallOrder(config.WinPe.OptionalComponents).Value!;
        var key = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            config.WinPe.IncludePortugueseLangPack,
            config.Locale,
            config.WinPe.ScratchSpaceMb);
        fs.AddFile(Path.Combine(cacheDir, $"winpe-template-{key}.wim"), "cached-wim"u8.ToArray());

        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.True(result.Value.UsedTemplateCache);
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Add-Package"));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Set-ScratchSpace:512"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Mount-Image"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Commit"));
    }

    private static (FakeBuildFileSystem Fs, string Aria2Hash) CreateDefaultFileSystem()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(DismPath, "dism"u8.ToArray());
        fs.AddFile(WinPeWimPath, "winpe-base-wim"u8.ToArray());
        fs.AddFile(AgentExePath, "agent-exe"u8.ToArray());

        var aria2Bytes = "aria2-binary-bytes"u8.ToArray();
        var aria2Hash = Convert.ToHexString(SHA256.HashData(aria2Bytes)).ToLowerInvariant();
        fs.AddFile(Aria2ExePath, aria2Bytes);
        fs.AddTextFile(Aria2ToolJsonPath, "{}");
        fs.AddTextFile(Aria2LicensePath, "GPL-2.0-or-later");

        fs.AddFile($@"{OcsDir}\pt-br\lp.cab", "lp"u8.ToArray());
        foreach (var id in WinPeOptionalComponentIds.DefaultEnabled)
        {
            fs.AddFile($@"{OcsDir}\{id}.cab", "cab"u8.ToArray());
            fs.AddFile($@"{OcsDir}\en-us\{id}_en-us.cab", "en"u8.ToArray());
            fs.AddFile($@"{OcsDir}\pt-br\{id}_pt-br.cab", "pt"u8.ToArray());
        }

        return (fs, aria2Hash);
    }

    private static WinPeEnvironmentStatus CreateReadyEnvironment() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, DismPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, WinPeWimPath, WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, @"C:\ADK\oscdimg.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private static WinPeBootImageBuildRequest CreateRequest(
        WinPeAutonomousConfig? config = null,
        IReadOnlyList<string>? driverDirs = null,
        string? templateCacheDir = null) =>
        new(
            Environment: CreateReadyEnvironment(),
            Config: config ?? new WinPeAutonomousConfig
            {
                WinPe = new WinPeImageBuildConfig
                {
                    OptionalComponents = [WinPeOptionalComponentIds.Wmi],
                    ExportCompactBootWim = false,
                },
            },
            WorkDirectory: WorkDir,
            PeAgentExecutablePath: AgentExePath,
            OutputBootWimPath: OutputBootWim,
            DriverDirectories: driverDirs,
            TemplateCacheDirectory: templateCacheDir);

    [Theory]
    [InlineData(WinPeFatalErrorShell.None, false)]
    [InlineData(WinPeFatalErrorShell.Cmd, true)]
    public void StartNetNeverEndsSilentlyAfterFailureOrWhenStaying(WinPeFatalErrorShell shell, bool stay)
    {
        var content = WinPeBootImageBuilder.BuildStartNetContent(shell, hasPowerShell: false, stay);

        Assert.Contains("if \"%errorlevel%\"==\"0\" goto ok", content, StringComparison.Ordinal);
        Assert.Contains(shell == WinPeFatalErrorShell.None ? "pause >nul" : "cmd.exe", content, StringComparison.Ordinal);
        Assert.Equal(stay, content.EndsWith(":ok\r\ncmd.exe\r\n", StringComparison.Ordinal));
    }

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

    private sealed class FakeProcessRunner(FakeBuildFileSystem fs) : IProcessRunner
    {
        public List<ProcessRunOptions> Invocations { get; } = [];
        public string? FailingArgument { get; init; }
        public string MountedImageInfoOutput { get; init; } = "No mounted images found.";
        public Action<IReadOnlyList<string>>? OnInvocation { get; init; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Invocations.Add(options);
            OnInvocation?.Invoke(options.Arguments);

            if (options.Arguments.Contains("/Get-MountedImageInfo"))
                return Task.FromResult(new ProcessRunResult(0, MountedImageInfoOutput, string.Empty, false));

            if (FailingArgument is not null && options.Arguments.Contains(FailingArgument))
                return Task.FromResult(new ProcessRunResult(1, string.Empty, $"Erro simulado em {FailingArgument}", false));

            // Simula criação do arquivo compactado pelo /Export-Image.
            var destArg = options.Arguments.FirstOrDefault(a => a.StartsWith("/DestinationImageFile:", StringComparison.Ordinal));
            if (destArg is not null)
            {
                var destPath = destArg["/DestinationImageFile:".Length..];
                fs.AddFile(destPath, "compact-boot-wim"u8.ToArray());
            }

            return Task.FromResult(new ProcessRunResult(0, "The operation completed successfully.", string.Empty, false));
        }
    }
}
