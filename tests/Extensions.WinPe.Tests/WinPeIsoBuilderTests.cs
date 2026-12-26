using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeIsoBuilderTests
{
    private const string KitsRoot = @"C:\Kits\10";
    private const string SetEnv = KitsRoot + @"\Assessment and Deployment Kit\Deployment Tools\DandISetEnv.bat";
    private const string Root = @"C:\Trabalho\amd64";
    private const string BootWim = Root + @"\media\sources\boot.wim";
    private const string Iso = @"C:\Saida\Win PE.iso";

    [Fact]
    public async Task CreateIsoAsyncRunsMakeWinPeMedia()
    {
        var disk = new Disk(SetEnv, BootWim);
        var runner = new Runner(disk, exitCode: 0, creates: Iso);

        var result = await Run(runner, disk, Iso);

        Assert.True(result.IsSuccess);
        Assert.Equal(["/d", "/s", "/c", "call", SetEnv, "&&", "MakeWinPEMedia", "/ISO", Root, Iso], runner.Last!.Arguments);
        Assert.Empty(disk.Deleted);
    }

    [Theory]
    [InlineData(1, Iso, OperationErrorCode.ProcessNonZeroExit, 1)]
    [InlineData(0, null, OperationErrorCode.Unknown, 0)]
    public async Task CreateIsoAsyncRemovesPartialIsoOnFailure(int exitCode, string? creates, OperationErrorCode expected, int deleted)
    {
        var disk = new Disk(SetEnv, BootWim);

        var result = await Run(new Runner(disk, exitCode, creates), disk, Iso);

        Assert.Equal(expected, result.ErrorCode);
        Assert.Equal(deleted, disk.Deleted.Count);
    }

    [Fact]
    public async Task CreateIsoAsyncNeverOverwritesExistingFile()
    {
        var disk = new Disk(SetEnv, BootWim, Iso);
        var runner = new Runner(disk, 0, Iso);

        var result = await Run(runner, disk, Iso);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
        Assert.Empty(disk.Deleted);
    }

    [Theory]
    [InlineData(@"saida.iso")]
    [InlineData(@"C:\a&b.iso")]
    [InlineData(@"C:\Saida\winpe.img")]
    public async Task CreateIsoAsyncRejectsInvalidDestination(string path)
    {
        var disk = new Disk(SetEnv, BootWim);
        var runner = new Runner(disk, 0, null);

        var result = await Run(runner, disk, path);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Null(runner.Last);
    }

    private static Task<OperationResult> Run(Runner runner, Disk disk, string iso)
    {
        var status = new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready, KitsRoot,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true),
            WinPeRequiredVersions.AdkAndWinPeVersion);

        return new WinPeIsoBuilder(runner, new Elevation(), disk)
            .CreateIsoAsync(status, new WinPeWorkspace(Root, Root + @"\media", BootWim), iso);
    }

    private sealed class Disk(params string[] files) : IWinPeFileSystem
    {
        private readonly HashSet<string> _files = new(files, StringComparer.OrdinalIgnoreCase);
        public List<string> Deleted { get; } = [];
        public void Add(string path) => _files.Add(path);
        public bool FileExists(string path) => _files.Contains(path);
        public bool DirectoryExists(string path) => false;
        public void DeleteDirectory(string path) => throw new NotSupportedException();
        public void DeleteFile(string path) => Deleted.Add(path);
    }

    private sealed class Runner(Disk disk, int exitCode, string? creates) : IProcessRunner
    {
        public ProcessRunOptions? Last { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            Last = options;
            if (creates is not null)
                disk.Add(creates);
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
