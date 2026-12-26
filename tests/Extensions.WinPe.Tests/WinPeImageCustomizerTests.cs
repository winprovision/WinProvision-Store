using WinProvision.Contracts.Operations;
using WinProvision.Contracts.WinPe;
using WinProvision.Core.Elevation;
using WinProvision.Core.Process;
using WinProvision.Extensions.WinPe;
using Xunit;

namespace Extensions.WinPe.Tests;

public sealed class WinPeImageCustomizerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winpe-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task CustomizeAsyncMountsCopiesAndCommits()
    {
        var runner = new Runner();

        var result = await Run(runner);

        Assert.True(result.IsSuccess);
        Assert.Equal(["/Mount-Image", "copy", "copy", "/Commit"], runner.Steps);
        Assert.False(Directory.Exists(Path.Combine(_root, "staging")));
    }

    [Theory]
    [InlineData("/Mount-Image", new[] { "/Mount-Image", "/Discard" })]
    [InlineData("copy", new[] { "/Mount-Image", "copy", "/Discard" })]
    [InlineData("/Commit", new[] { "/Mount-Image", "copy", "copy", "/Commit", "/Discard" })]
    public async Task CustomizeAsyncDiscardsWhenAStepFails(string failing, string[] expected)
    {
        var runner = new Runner { Failing = failing };

        var result = await Run(runner);

        Assert.Equal(OperationErrorCode.ProcessNonZeroExit, result.ErrorCode);
        Assert.Equal(expected, runner.Steps);
    }

    [Fact]
    public async Task CustomizeAsyncDiscardsWhenCancelledBetweenSteps()
    {
        using var cancel = new CancellationTokenSource();
        var runner = new Runner { AfterMount = cancel.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(runner, token: cancel.Token));

        Assert.Equal(["/Mount-Image", "/Discard"], runner.Steps);
    }

    [Fact]
    public async Task CustomizeAsyncRefusesPendingMount()
    {
        Directory.CreateDirectory(Path.Combine(_root, "mount", "Windows"));
        var runner = new Runner();

        var result = await Run(runner);

        Assert.Equal(OperationErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(runner.Steps);
    }

    private Task<OperationResult> Run(Runner runner, CancellationToken token = default)
    {
        var bootWim = Path.Combine(_root, "boot.wim");
        File.WriteAllBytes(bootWim, [1]);
        var status = new WinPeEnvironmentStatus(
            WinPeEnvironmentHealth.Ready, _root,
            new WinPeComponentStatus(WinPeComponentKind.DeploymentTools, true, @"C:\adk\dism.exe"),
            new WinPeComponentStatus(WinPeComponentKind.WinPeAddon, true),
            new WinPeComponentStatus(WinPeComponentKind.Oscdimg, true),
            WinPeRequiredVersions.AdkAndWinPeVersion);

        return new WinPeImageCustomizer(runner, new Elevation())
            .CustomizeAsync(status, new WinPeWorkspace(_root, _root, bootWim), "echo oi"u8.ToArray(), cancellationToken: token);
    }

    private sealed class Runner : IProcessRunner
    {
        public List<string> Steps { get; } = [];
        public string? Failing { get; init; }
        public Action? AfterMount { get; init; }

        public Task<ProcessRunResult> RunAsync(ProcessRunOptions options, CancellationToken cancellationToken = default)
        {
            var step = options.Arguments.First(a => a is "/Mount-Image" or "copy" or "/Commit" or "/Discard");
            Steps.Add(step);
            if (step == "/Mount-Image") AfterMount?.Invoke();
            return Task.FromResult(new ProcessRunResult(step == Failing ? 1 : 0, string.Empty, "erro", false));
        }
    }

    private sealed class Elevation : IElevationService
    {
        public Task<OperationResult<ElevatedCommand>> PrepareAsync(
            string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResults.Ok(new ElevatedCommand(fileName, arguments)));
    }
}
