using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeWorkspaceBuilderTests
{
    private const string KitsRoot = @"C:\Program Files (x86)\Windows Kits\10";
    private const string SetEnv = KitsRoot + @"\Assessment and Deployment Kit\Deployment Tools\DandISetEnv.bat";
    private const string Work = @"C:\Trabalho\WinPE amd64";
    private const string BootWim = Work + @"\media\sources\boot.wim";

    [Fact]
    public async Task CreateAsyncRunsCopypeInsideDeploymentEnvironment()
    {
        var disk = new Disk(SetEnv);
        var runner = new Runner(disk, exitCode: 0, creates: BootWim);

        var result = await Build(runner, disk).CreateAsync(Status(), Work);

        Assert.True(result.IsSuccess);
        Assert.Equal(BootWim, result.Value!.BootWimPath);
        Assert.Equal(["/d", "/s", "/c", "call", SetEnv, "&&", "copype", "amd64", Work], runner.Last!.Arguments);
        Assert.Empty(disk.Deleted);
    }

    [Theory]
    [InlineData(1, BootWim, OperationErrorCode.ProcessNonZeroExit)]
    [InlineData(0, null, OperationErrorCode.Unknown)]
    public async Task CreateAsyncRemovesWhatItCreatedWhenCopypeFails(int exitCode, string? creates, OperationErrorCode expected)
    {
        var disk = new Disk(SetEnv);

        var result = await Build(new Runner(disk, exitCode, creates), disk).CreateAsync(Status(), Work);

        Assert.Equal(expected, result.ErrorCode);
        Assert.Equal([Work], disk.Deleted);
    }

    [Fact]
    public async Task CreateAsyncNeverTouchesExistingDestination()
    {
        var disk = new Disk(SetEnv);
        disk.Directories.Add(Work);
        var runner = new Runner(disk, 0, BootWim);

        var result = await Build(runner, disk).CreateAsync(Status(), Work);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
        Assert.Empty(disk.Deleted);
    }

    [Theory]
    [InlineData(@"relativo\pasta")]
    [InlineData(@"C:\a&calc")]
    [InlineData(@"C:\%TEMP%")]
    public async Task CreateAsyncRejectsUnsafePath(string path)
    {
        var disk = new Disk(SetEnv);
        var runner = new Runner(disk, 0, null);

        var result = await Build(runner, disk).CreateAsync(Status(), path);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
    }

    [Fact]
    public async Task CreateAsyncRequiresReadyEnvironment()
    {
        var disk = new Disk(SetEnv);
        var runner = new Runner(disk, 0, BootWim);

        var result = await Build(runner, disk).CreateAsync(Status(WinPeEnvironmentHealth.Outdated), Work);

        Assert.False(result.IsSuccess);
        Assert.Null(runner.Last);
    }

    private static WinPeWorkspaceBuilder Build(Runner runner, Disk disk) => new(runner, new Elevation(), disk);

    private static WinPeEnvironmentStatus Status(WinPeEnvironmentHealth health = WinPeEnvironmentHealth.Ready) =>
        new(health, KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true),
            WinPeRequiredVersions.AdkAndWinPeVersion);

    private sealed class Disk(params string[] files) : IWinPeFileSystem
    {
        public HashSet<string> Files { get; } = new(files, StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Deleted { get; } = [];
        public bool FileExists(string path) => Files.Contains(path);
        public bool DirectoryExists(string path) => Directories.Contains(path);
        public void DeleteDirectory(string path) => Deleted.Add(path);
        public void DeleteFile(string path) => Deleted.Add(path);
    }

    private sealed class Runner(Disk disk, int exitCode, string? creates) : IProcessRunner
    {
        public ProcessRunOptions? Last { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Last = options;
            disk.Directories.Add(Work);
            if (creates is not null)
                disk.Files.Add(creates);
            return Task.FromResult(new ProcessRunResult(exitCode, string.Empty, "erro", false));
        }
    }

    private sealed class Elevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }
}
