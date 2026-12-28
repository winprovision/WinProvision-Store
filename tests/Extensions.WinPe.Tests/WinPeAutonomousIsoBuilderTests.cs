using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe.Build;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeAutonomousIsoBuilderTests
{
    private const string KitsRoot = @"C:\ADK";
    private const string OscdimgDir = @"C:\ADK\Assessment and Deployment Kit\Deployment Tools\amd64\Oscdimg";
    private const string OscdimgExe = $@"{OscdimgDir}\oscdimg.exe";
    private const string Etfsboot = $@"{OscdimgDir}\etfsboot.com";
    private const string Efisys = $@"{OscdimgDir}\efisys.bin";
    private const string EfisysNoPrompt = $@"{OscdimgDir}\efisys_noprompt.bin";
    private const string StagingDir = @"C:\Staging\WinPeMedia";
    private const string OutputIso = @"C:\Out\winprovision-winpe.iso";

    [Theory]
    [InlineData(false, Efisys)]
    [InlineData(true, EfisysNoPrompt)]
    public async Task BuildAsync_PassesExactOscdimgArgumentsWithoutCmdExe(bool bootWithoutPrompt, string expectedEfisys)
    {
        var fs = CreateBaseFileSystem();
        var runner = new FakeProcessRunner((options, _) =>
        {
            fs.AddFile(OutputIso, "iso-content-bytes"u8.ToArray());
            return new ProcessRunResult(0, "Done.", string.Empty, false);
        });

        var builder = new WinPeAutonomousIsoBuilder(runner, fs);
        var result = await builder.BuildAsync(new WinPeAutonomousIsoBuildRequest(
            Environment: CreateReadyEnvironment(),
            MediaDirectory: StagingDir,
            OutputIsoPath: OutputIso,
            BootWithoutPrompt: bootWithoutPrompt));

        Assert.True(result.IsSuccess, result.Message);
        Assert.NotNull(result.Value);
        Assert.Equal(OutputIso, result.Value.OutputIsoPath);
        Assert.Equal(bootWithoutPrompt, result.Value.BootWithoutPrompt);
        Assert.True(result.Value.SizeBytes > 0);

        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal(OscdimgExe, invocation.FileName);
        Assert.DoesNotContain("cmd.exe", invocation.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.True(invocation.CloseStandardInput);
        Assert.Equal(
            [
                "-m",
                "-o",
                "-u2",
                "-udfver102",
                $"-bootdata:2#p0,e,b{Etfsboot}#pEF,e,b{expectedEfisys}",
                StagingDir,
                OutputIso,
            ],
            invocation.Arguments);
    }

    [Fact]
    public async Task BuildAsync_WhenStagingMarkerMissing_RefusesWithoutRunningOscdimg()
    {
        var fs = CreateBaseFileSystem();
        fs.DeleteFile(Path.Combine(StagingDir, WinPeAutonomousMediaStager.MediaMarkerFileName));

        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var result = await new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(new WinPeAutonomousIsoBuildRequest(
            Environment: CreateReadyEnvironment(),
            MediaDirectory: StagingDir,
            OutputIsoPath: OutputIso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildAsync_WhenOutputIsoAlreadyExists_RefusesWithoutOverwritingOrDeletingIt()
    {
        var fs = CreateBaseFileSystem();
        fs.AddTextFile(OutputIso, "iso-existente-do-usuario");

        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var result = await new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(new WinPeAutonomousIsoBuildRequest(
            Environment: CreateReadyEnvironment(),
            MediaDirectory: StagingDir,
            OutputIsoPath: OutputIso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
        Assert.True(fs.FileExists(OutputIso));
        Assert.Equal("iso-existente-do-usuario", fs.ReadAllText(OutputIso));
    }

    [Fact]
    public async Task BuildAsync_WhenOutputIsoIsInsideStagingDirectory_RefusesWithoutRunningOscdimg()
    {
        var fs = CreateBaseFileSystem();
        var insideIso = Path.Combine(StagingDir, "sub", "winpe.iso");

        var runner = new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty, false));
        var result = await new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(new WinPeAutonomousIsoBuildRequest(
            Environment: CreateReadyEnvironment(),
            MediaDirectory: StagingDir,
            OutputIsoPath: insideIso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildAsync_WhenOscdimgFailsAfterCreatingPartialIso_DeletesPartialIso()
    {
        var fs = CreateBaseFileSystem();
        var runner = new FakeProcessRunner((_, _) =>
        {
            fs.AddFile(OutputIso, [1, 2, 3]);
            return new ProcessRunResult(1, string.Empty, "erro simulado", false);
        });

        var result = await new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(new WinPeAutonomousIsoBuildRequest(
            Environment: CreateReadyEnvironment(),
            MediaDirectory: StagingDir,
            OutputIsoPath: OutputIso));

        Assert.False(result.IsSuccess);
        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.False(fs.FileExists(OutputIso));
    }

    [Fact]
    public async Task BuildAsync_WhenCancelledMidway_DeletesPartialIso()
    {
        var fs = CreateBaseFileSystem();
        using var cts = new CancellationTokenSource();

        var runner = new FakeProcessRunner((_, _) =>
        {
            fs.AddFile(OutputIso, [1, 2, 3]);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(
                new WinPeAutonomousIsoBuildRequest(
                    Environment: CreateReadyEnvironment(),
                    MediaDirectory: StagingDir,
                    OutputIsoPath: OutputIso),
                cancellationToken: cts.Token));

        Assert.False(fs.FileExists(OutputIso));
    }

    [Fact]
    public async Task BuildAsync_WhenProcessStillRunningOnCancel_DoesNotDeleteOutputFile()
    {
        var fs = CreateBaseFileSystem();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var runner = new FakeProcessRunner((_, _) =>
        {
            fs.AddFile(OutputIso, [1, 2, 3]);
            throw new ProcessStillRunningException(OscdimgExe, cts.Token);
        });

        await Assert.ThrowsAsync<ProcessStillRunningException>(() =>
            new WinPeAutonomousIsoBuilder(runner, fs).BuildAsync(
                new WinPeAutonomousIsoBuildRequest(
                    Environment: CreateReadyEnvironment(),
                    MediaDirectory: StagingDir,
                    OutputIsoPath: OutputIso),
                cancellationToken: CancellationToken.None));

        Assert.True(fs.FileExists(OutputIso));
    }

    private static FakeBuildFileSystem CreateBaseFileSystem()
    {
        var fs = new FakeBuildFileSystem();
        fs.AddFile(OscdimgExe, "oscdimg"u8.ToArray());
        fs.AddFile(Etfsboot, "etfsboot"u8.ToArray());
        fs.AddFile(Efisys, "efisys"u8.ToArray());
        fs.AddFile(EfisysNoPrompt, "efisys-noprompt"u8.ToArray());
        fs.AddTextFile(Path.Combine(StagingDir, WinPeAutonomousMediaStager.MediaMarkerFileName), "WinProvision WinPE Media Staging\n");
        fs.AddFile(Path.Combine(StagingDir, "EFI", "Boot", "bootx64.efi"), "uefi-boot"u8.ToArray());
        fs.AddFile(Path.Combine(StagingDir, "sources", "boot.wim"), "boot-wim"u8.ToArray());
        return fs;
    }

    private static WinPeEnvironmentStatus CreateReadyEnvironment() =>
        new(
            WinPeEnvironmentHealth.Ready,
            KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, @"C:\ADK\dism.exe", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true, @"C:\ADK\winpe.wim", WinPeRequiredVersions.AdkAndWinPeVersion),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true, OscdimgExe, WinPeRequiredVersions.AdkAndWinPeVersion),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private sealed class FakeProcessRunner(Func<ProcessRunOptions, CancellationToken, ProcessRunResult> handler) : IProcessRunner
    {
        public List<ProcessRunOptions> Invocations { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Invocations.Add(options);
            return Task.FromResult(handler(options, cancellationToken));
        }
    }
}
