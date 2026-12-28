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
    public async Task BuildAsync_WhenDriverFails_CommitsImageWithWarning()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddFile(@"C:\Drivers\bom.inf", "inf"u8.ToArray());
        fs.AddFile(@"C:\Drivers\ruim.inf", "inf"u8.ToArray());
        var output = "Installing 1 of 2 - C:\\Drivers\\bom.inf: The driver package was successfully installed.\r\n"
            + "Installing 2 of 2 - C:\\Drivers\\ruim.inf: Error - An error occurred.\r\n";

        var (result, runner) = await BuildWithDriversAsync(fs, aria2Hash, new ProcessRunResult(2, output, string.Empty, false));

        Assert.True(result.IsSuccess, result.Message);
        var warning = Assert.Single(result.Value!.Warnings);
        Assert.Contains("- ruim.inf: Error", warning);
        Assert.DoesNotContain("bom.inf", warning);
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Commit"));
        Assert.True(fs.FileExists(OutputBootWim));
    }

    [Fact]
    public async Task BuildAsync_WhenDriverStepTimesOut_FailsAndDiscards()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddFile(@"C:\Drivers\net.inf", "inf"u8.ToArray());

        var (result, runner) = await BuildWithDriversAsync(fs, aria2Hash, new ProcessRunResult(-1, string.Empty, string.Empty, true));

        Assert.Equal(OperationErrorCode.Timeout, result.ErrorCode);
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Discard"));
        Assert.False(fs.FileExists(OutputBootWim));
    }

    [Fact]
    public async Task BuildAsync_WhenDriverFolderHasNoInf_SkipsDismWithWarning()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddFile(@"C:\Drivers\leia-me.txt", "x"u8.ToArray());

        var (result, runner) = await BuildWithDriversAsync(fs, aria2Hash, driverResult: null);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains(".inf", Assert.Single(result.Value!.Warnings));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Add-Driver"));
    }

    private static async Task<(OperationResult<WinPeBootImageBuildResult> Result, FakeProcessRunner Runner)> BuildWithDriversAsync(
        FakeBuildFileSystem fs,
        string aria2Hash,
        ProcessRunResult? driverResult)
    {
        var runner = new FakeProcessRunner(fs)
        {
            CustomHandler = options => options.Arguments.Contains("/Add-Driver") ? driverResult : null,
        };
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
                ExportCompactBootWim = false,
                InjectDriversIntoBootWim = true,
            },
        };

        return (await builder.BuildAsync(CreateRequest(config, driverDirs: [@"C:\Drivers"])), runner);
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
        var baseWimHash = await fs.ComputeSha256HexAsync(WinPeWimPath);
        var key = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            config.WinPe.IncludePortugueseLangPack,
            config.Locale,
            config.WinPe.ScratchSpaceMb,
            baseWimHash);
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
        Assert.Equal([WinPeOptionalComponentIds.Wmi], result.Value.InstalledComponents);
        Assert.Empty(result.Value.Warnings);
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Add-Package"));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Set-ScratchSpace:512"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Mount-Image"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Commit"));
    }

    [Fact]
    public async Task BuildAsync_WhenTemplateCacheCopyIsCancelled_RemovesTempFileAndLeavesNoTemplate()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();
        var cachePath = await ComputeExpectedCachePathAsync(fs, cacheDir, config, installPortugueseLangPack: true);
        var cacheTmpPath = $"{cachePath}.tmp";

        var cacheCopies = new List<string>();
        using var cts = new CancellationTokenSource();
        fs.OnAfterCopy = (_, dst) =>
        {
            if (dst.StartsWith(cacheDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                cacheCopies.Add(dst);
                cts.Cancel();
            }
        };

        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir), cancellationToken: cts.Token));

        Assert.Contains(cacheTmpPath, cacheCopies);
        Assert.False(fs.FileExists(cachePath));
        Assert.False(fs.FileExists(cacheTmpPath));
    }

    [Fact]
    public async Task BuildAsync_WhenTemplateCacheCopyThrowsNonIoException_RemovesTempFileAndRethrows()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();
        var cachePath = await ComputeExpectedCachePathAsync(fs, cacheDir, config, installPortugueseLangPack: true);
        var cacheTmpPath = $"{cachePath}.tmp";

        var cacheCopies = new List<string>();
        fs.OnAfterCopy = (_, dst) =>
        {
            if (dst.StartsWith(cacheDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                cacheCopies.Add(dst);
                throw new InvalidOperationException("Falha simulada na cópia do cache.");
            }
        };

        var runner = new FakeProcessRunner(fs);
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir)));

        Assert.Contains(cacheTmpPath, cacheCopies);
        Assert.False(fs.FileExists(cachePath));
        Assert.False(fs.FileExists(cacheTmpPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildAsync_WhenTemplateCacheWriteThrowsIoOrUnauthorized_AddsWarningRemovesTempAndSucceeds(bool unauthorized)
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();
        var cachePath = await ComputeExpectedCachePathAsync(fs, cacheDir, config, installPortugueseLangPack: true);
        var cacheTmpPath = $"{cachePath}.tmp";

        var cacheCopies = new List<string>();
        fs.OnAfterCopy = (_, dst) =>
        {
            if (dst.StartsWith(cacheDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                cacheCopies.Add(dst);
                throw unauthorized
                    ? new UnauthorizedAccessException("Acesso negado ao cache.")
                    : new IOException("Disco cheio no cache.");
            }
        };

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
        Assert.True(fs.FileExists(OutputBootWim));
        Assert.Contains(cacheTmpPath, cacheCopies);
        Assert.False(fs.FileExists(cachePath));
        Assert.False(fs.FileExists(cacheTmpPath));
        Assert.Contains(result.Value.Warnings, w => w.Contains("cache de template", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BuildAsync_WhenCachedTemplateFailsToMount_DiscardsDeletesTemplateAndRebuildsFromBase()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = new WinPeAutonomousConfig
        {
            WinPe = new WinPeImageBuildConfig
            {
                OptionalComponents = [WinPeOptionalComponentIds.StorageWmi],
                IncludePortugueseLangPack = true,
                ScratchSpaceMb = 512,
                ExportCompactBootWim = false,
                InjectDriversIntoBootWim = false,
            },
        };

        var cachePath = await ComputeExpectedCachePathAsync(fs, cacheDir, config, installPortugueseLangPack: true);
        var corruptedBytes = "template-corrompido"u8.ToArray();
        fs.AddFile(cachePath, corruptedBytes);

        var copiedBaseOverWorkWim = false;
        fs.OnAfterCopy = (src, dst) =>
        {
            if (string.Equals(src, Path.GetFullPath(WinPeWimPath), StringComparison.OrdinalIgnoreCase)
                && string.Equals(dst, Path.GetFullPath(Path.Combine(WorkDir, "boot.wim")), StringComparison.OrdinalIgnoreCase))
            {
                copiedBaseOverWorkWim = true;
            }
        };

        var mountCalls = 0;
        var templateExistedOnSecondMount = true;
        var runner = new FakeProcessRunner(fs)
        {
            CustomHandler = options =>
            {
                if (!options.Arguments.Contains("/Mount-Image"))
                    return null;

                mountCalls++;
                if (mountCalls == 1)
                    return new ProcessRunResult(1, string.Empty, "Imagem corrompida.", false);

                templateExistedOnSecondMount = fs.FileExists(cachePath);
                return new ProcessRunResult(0, "The operation completed successfully.", string.Empty, false);
            },
        };

        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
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
        Assert.Contains(@"pt-br\lp.cab", result.Value.InstalledLanguagePackages);
        Assert.Contains(result.Value.Warnings, w => w.Contains("falhou ao montar", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(2, mountCalls);
        Assert.False(templateExistedOnSecondMount);
        Assert.True(copiedBaseOverWorkWim);
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Unmount-Image") && i.Arguments.Contains("/Discard"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Add-Package"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-ScratchSpace:512"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Commit"));

        Assert.True(fs.FileExists(cachePath));
        Assert.False(fs.FileExists($"{cachePath}.tmp"));
        Assert.NotEqual(corruptedBytes, fs.Files[Path.GetFullPath(cachePath)]);
        Assert.Equal("winpe-base-wim"u8.ToArray(), fs.Files[Path.GetFullPath(cachePath)]);
    }

    [Fact]
    public async Task BuildAsync_WhenCachedTemplateAndBaseBothFailToMount_RetriesAtMostOnceAndReturnsError()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();
        var cachePath = await ComputeExpectedCachePathAsync(fs, cacheDir, config, installPortugueseLangPack: true);
        fs.AddFile(cachePath, "template-corrompido"u8.ToArray());

        var runner = new FakeProcessRunner(fs) { FailingArgument = "/Mount-Image" };
        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(2, runner.Invocations.Count(i => i.Arguments.Contains("/Mount-Image")));
        Assert.False(fs.FileExists(cachePath));
    }

    [Fact]
    public void ComputeTemplateCacheKey_UsesV2AndChangesWithBaseWimHashAndPtBrFlag()
    {
        var ordered = WinProvision.Extensions.WinPe.WinPeOptionalComponentsCatalog
            .ResolveInstallOrder([WinPeOptionalComponentIds.Wmi]).Value!;
        var locale = new WinPeLocaleConfig();
        var hashA = new string('a', 64);
        var hashB = new string('b', 64);

        var expectedPayload =
            $"v2|{WinPeRequiredVersions.AdkAndWinPeVersion}|wim={hashA}|{WinPeOptionalComponentIds.Wmi}|ptbr=True|lang={locale.Language}|kb={locale.Keyboard}|tz={locale.TimeZone}|scratch=512";
        var expectedKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expectedPayload)).AsSpan(0, 16)).ToLowerInvariant();

        var keyWithPtBr = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            installPortugueseLangPack: true,
            locale,
            scratchSpaceMb: 512,
            hashA);
        var keyWithUpperHash = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            installPortugueseLangPack: true,
            locale,
            scratchSpaceMb: 512,
            hashA.ToUpperInvariant());
        var keyWithoutPtBr = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            installPortugueseLangPack: false,
            locale,
            scratchSpaceMb: 512,
            hashA);
        var keyWithDifferentWim = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            installPortugueseLangPack: true,
            locale,
            scratchSpaceMb: 512,
            hashB);

        Assert.Equal(expectedKey, keyWithPtBr);
        Assert.Equal(keyWithPtBr, keyWithUpperHash);
        Assert.NotEqual(keyWithPtBr, keyWithoutPtBr);
        Assert.NotEqual(keyWithPtBr, keyWithDifferentWim);
    }

    [Fact]
    public async Task BuildAsync_WhenTemplateCacheUsedWithoutPtBrLp_KeepsMissingLanguagePackWarningAndInvalidatesWhenLpAdded()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var lpPath = $@"{OcsDir}\pt-br\lp.cab";
        fs.DeleteFile(lpPath);

        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();

        var builder1 = new WinPeBootImageBuilder(
            new FakeProcessRunner(fs) { EmptyMountDirOnUnmount = true },
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);
        var first = await builder1.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(first.IsSuccess, first.Message);
        Assert.False(first.Value!.UsedTemplateCache);
        Assert.Contains(first.Value.Warnings, w => w.Contains("lp.cab", StringComparison.OrdinalIgnoreCase));

        var runner2 = new FakeProcessRunner(fs) { EmptyMountDirOnUnmount = true };
        var builder2 = new WinPeBootImageBuilder(
            runner2,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);
        var second = await builder2.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(second.IsSuccess, second.Message);
        Assert.True(second.Value!.UsedTemplateCache);
        Assert.Contains(second.Value.Warnings, w => w.Contains("lp.cab", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(runner2.Invocations, i => i.Arguments.Contains("/Add-Package"));

        fs.AddFile(lpPath, "lp"u8.ToArray());
        var runner3 = new FakeProcessRunner(fs) { EmptyMountDirOnUnmount = true };
        var builder3 = new WinPeBootImageBuilder(
            runner3,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);
        var third = await builder3.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(third.IsSuccess, third.Message);
        Assert.False(third.Value!.UsedTemplateCache);
        Assert.Contains(@"pt-br\lp.cab", third.Value.InstalledLanguagePackages);
        Assert.DoesNotContain(third.Value.Warnings, w => w.Contains("lp.cab", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(runner3.Invocations, i => i.Arguments.Contains("/Add-Package") && i.Arguments.Contains($"/PackagePath:{lpPath}"));
    }

    [Fact]
    public async Task BuildAsync_WhenBaseWinPeWimChanges_InvalidatesTemplateCache()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        var cacheDir = @"C:\Cache";
        var config = CreateSimpleCacheConfig();

        var builder = new WinPeBootImageBuilder(
            new FakeProcessRunner(fs) { EmptyMountDirOnUnmount = true },
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var first = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(first.IsSuccess, first.Message);
        Assert.False(first.Value!.UsedTemplateCache);

        var second = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(second.IsSuccess, second.Message);
        Assert.True(second.Value!.UsedTemplateCache);

        fs.AddFile(WinPeWimPath, "winpe-base-wim-atualizado"u8.ToArray());
        var third = await builder.BuildAsync(CreateRequest(config, templateCacheDir: cacheDir));
        Assert.True(third.IsSuccess, third.Message);
        Assert.False(third.Value!.UsedTemplateCache);
    }

    [Fact]
    public async Task BuildAsync_WhenLanguageIsEsEsAndPtBrInstalled_UsesSysAndUserLocaleInsteadOfAllIntl()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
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
                Language = "es-ES",
                Keyboard = "0c0a:0000040a",
                TimeZone = "Romance Standard Time",
            },
            WinPe = new WinPeImageBuildConfig
            {
                OptionalComponents = [WinPeOptionalComponentIds.Wmi],
                IncludePortugueseLangPack = true,
                ScratchSpaceMb = 512,
                ExportCompactBootWim = false,
                InjectDriversIntoBootWim = false,
            },
        };

        var result = await builder.BuildAsync(CreateRequest(config));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Contains(@"pt-br\lp.cab", result.Value.InstalledLanguagePackages);
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Any(a => a.StartsWith("/Set-AllIntl:", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-SysLocale:es-ES"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-UserLocale:es-ES"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-InputLocale:0c0a:0000040a"));
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("/Set-TimeZone:Romance Standard Time"));
    }

    [Fact]
    public async Task CleanupOrphanMountsAsync_WhenFirstDiscardFails_RemountsAndRetriesDiscardOnce()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddTextFile(Path.Combine(WorkDir, WinPeBootImageBuilder.WorkMarkerFileName), "marker");

        var discardAttempts = 0;
        var runner = new FakeProcessRunner(fs)
        {
            MountedImageInfoOutput = $"""
                Deployment Image Servicing and Management tool
                Mounted images:

                Mount Dir : C:\OtherTool\mount
                Image File : C:\OtherTool\boot.wim
                Image Index : 1
                Status : Needs Remount

                Mount Dir : {WorkDir}\mount
                Image File : {WorkDir}\boot.wim
                Image Index : 1
                Status : Needs Remount
                """,
            CustomHandler = options =>
            {
                if (options.Arguments.Contains("/Discard"))
                {
                    discardAttempts++;
                    if (discardAttempts == 1)
                        return new ProcessRunResult(1, string.Empty, "mount inaccessible", false);
                    return new ProcessRunResult(0, "The operation completed successfully.", string.Empty, false);
                }

                return null;
            },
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

        var afterInfo = runner.Invocations.Skip(1).Select(i => i.Arguments).ToList();
        Assert.Equal(3, afterInfo.Count);
        Assert.Equal(["/English", "/Unmount-Image", $@"/MountDir:{WorkDir}\mount", "/Discard"], afterInfo[0]);
        Assert.Equal(["/English", "/Remount-Image", $@"/MountDir:{WorkDir}\mount"], afterInfo[1]);
        Assert.Equal(["/English", "/Unmount-Image", $@"/MountDir:{WorkDir}\mount", "/Discard"], afterInfo[2]);
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Cleanup-Mountpoints"));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Any(a => a.Contains(@"C:\OtherTool\mount", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task CleanupOrphanMountsAsync_WhenDiscardStillFailsAfterRemount_ReturnsErrorWithoutLoop()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddTextFile(Path.Combine(WorkDir, WinPeBootImageBuilder.WorkMarkerFileName), "marker");

        var runner = new FakeProcessRunner(fs)
        {
            FailingArgument = "/Discard",
            MountedImageInfoOutput = $"""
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

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(1, runner.Invocations.Count(i => i.Arguments.Contains("/Remount-Image")));
        Assert.Equal(2, runner.Invocations.Count(i => i.Arguments.Contains("/Discard")));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Cleanup-Mountpoints"));
    }

    [Fact]
    public async Task CleanupOrphanMountsAsync_WhenRemountFails_ReturnsErrorWithDiscardCode()
    {
        var (fs, aria2Hash) = CreateDefaultFileSystem();
        fs.AddTextFile(Path.Combine(WorkDir, WinPeBootImageBuilder.WorkMarkerFileName), "marker");

        var runner = new FakeProcessRunner(fs)
        {
            MountedImageInfoOutput = $"""
                Mount Dir : {WorkDir}\mount
                Image File : {WorkDir}\boot.wim
                Image Index : 1
                Status : Needs Remount
                """,
            CustomHandler = options =>
            {
                if (options.Arguments.Contains("/Discard"))
                    return new ProcessRunResult(50, string.Empty, "discard failed", false);
                if (options.Arguments.Contains("/Remount-Image"))
                    return new ProcessRunResult(2, string.Empty, "remount failed", false);
                return null;
            },
        };

        var builder = new WinPeBootImageBuilder(
            runner,
            new FakeExecutionEnvironment(PrivilegeLevel.Administrator),
            new FakeToolLocator(Aria2ExePath, aria2Hash),
            fs,
            expectedAria2Sha256: aria2Hash);

        var result = await builder.CleanupOrphanMountsAsync(CreateReadyEnvironment(), WorkDir);

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(50, result.NativeExitCode);
        Assert.Equal(1, runner.Invocations.Count(i => i.Arguments.Contains("/Remount-Image")));
        Assert.Equal(1, runner.Invocations.Count(i => i.Arguments.Contains("/Discard")));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("/Cleanup-Mountpoints"));
    }

    private static WinPeAutonomousConfig CreateSimpleCacheConfig() =>
        new()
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

    private static async Task<string> ComputeExpectedCachePathAsync(
        FakeBuildFileSystem fs,
        string cacheDir,
        WinPeAutonomousConfig config,
        bool installPortugueseLangPack)
    {
        var ordered = WinProvision.Extensions.WinPe.WinPeOptionalComponentsCatalog
            .ResolveInstallOrder(config.WinPe.OptionalComponents).Value!;
        var baseWimHash = await fs.ComputeSha256HexAsync(WinPeWimPath);
        var key = WinPeBootImageBuilder.ComputeTemplateCacheKey(
            WinPeRequiredVersions.AdkAndWinPeVersion,
            ordered,
            installPortugueseLangPack,
            config.Locale,
            config.WinPe.ScratchSpaceMb,
            baseWimHash);
        return Path.Combine(cacheDir, $"winpe-template-{key}.wim");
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
        public Func<ProcessRunOptions, ProcessRunResult?>? CustomHandler { get; init; }

        /// <summary>Esvazia a pasta ao desmontar, como o DISM. Desligado por padrão: vários testes leem a montagem depois da geração.</summary>
        public bool EmptyMountDirOnUnmount { get; init; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Invocations.Add(options);
            OnInvocation?.Invoke(options.Arguments);

            if (CustomHandler?.Invoke(options) is { } customResult)
                return Task.FromResult(customResult);

            if (options.Arguments.Contains("/Get-MountedImageInfo"))
                return Task.FromResult(new ProcessRunResult(0, MountedImageInfoOutput, string.Empty, false));

            if (FailingArgument is not null && options.Arguments.Contains(FailingArgument))
                return Task.FromResult(new ProcessRunResult(1, string.Empty, $"Erro simulado em {FailingArgument}", false));

            if (EmptyMountDirOnUnmount && options.Arguments.Contains("/Unmount-Image"))
            {
                var mountDir = options.Arguments.Single(a => a.StartsWith("/MountDir:", StringComparison.Ordinal))["/MountDir:".Length..];
                var prefix = mountDir + Path.DirectorySeparatorChar;
                foreach (var file in fs.Files.Keys.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                    fs.Files.Remove(file);
                fs.Directories.RemoveWhere(d => d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }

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
